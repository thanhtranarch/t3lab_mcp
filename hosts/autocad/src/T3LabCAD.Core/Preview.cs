using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using AcRx = Autodesk.AutoCAD.Runtime;

namespace T3LabCAD.Core
{
    /// <summary>
    /// Review before apply for the write tools registered with preview: true (docs/review-before-apply.md). The same contract
    /// as T3Lab Revit MCP (its Preview.cs); ids are AutoCAD handles (text, field "id").
    ///
    /// Dry run (dry_run=true, preview_fidelity "executed"): the tool runs for real in its one top-level transaction, so its own
    /// checks happen as on apply; what it created, changed and erased is read from the transaction (GetAllObjects: IsNewObject,
    /// IsErased, IsModified) and from the Database events ObjectAppended / ObjectModified / ObjectErased, the "after" values
    /// are read while the transaction is open, then the transaction is ABORTED and the "before" values are read again.
    /// [ASSUMPTION, to test in AutoCAD: Transaction.Abort rolls back everything the handler did through the transaction and
    /// its nested transactions (DeepCloneObjects included) and leaves no undo mark.]
    ///
    /// Apply (preview_token=...): the token is redeemed (PreviewTokens: single use, 15 min, same tool, same argument hash, same
    /// drawing, and the drawing's state unchanged) and the call runs once, committed as one transaction under the document
    /// lock as without a token. Anything else is refused with stale_preview before the drawing is touched. After the commit
    /// every previewed row is read again (verify).
    ///
    /// Drawing state = a change counter fed by the Database events and by U / UNDO / REDO (the dry run's own events are not
    /// counted), plus a fingerprint: SHA-256 of the "before" values of every object the preview touched, read again at apply.
    /// The fingerprint catches a change to those objects even where AutoCAD raised no event (undo).
    /// [ASSUMPTION: the Database events fire for changes by the user, commands and undo; when they do not, the fingerprint
    /// still covers the touched objects.]
    ///
    /// Main thread only (AutoCAD API); the token store and the counters are in PreviewTokens.cs.
    /// </summary>
    internal static class Preview
    {
        internal static readonly DocStates Docs = new DocStates();
        internal static readonly PreviewTokens Tokens = new PreviewTokens();

        /// <summary>Rows in one answer (changes_total counts them all), objects compared one by one, mismatches listed by verify.</summary>
        const int MaxRows = 5000, MaxCompared = 2000, MaxMismatched = 200;

        /// <summary>The health capability T3Lab Harness looks for.</summary>
        public const string Capability = "dry_run";

        /// <summary>How previews are made here: the tool ran and was rolled back.</summary>
        public const string Fidelity = "executed";

        /// <summary>dry_run=true on a Preview tool, never throwing (Agent Cursors asks before the call is checked).</summary>
        public static bool IsDryRun(ToolDef def, Args args)
        {
            if (def == null || !def.Preview) return false;
            try { return args.Bool(Registry.DryRunArg, false); }
            catch (ToolError) { return false; }
        }

        /// <summary>
        /// Why this call of a Preview tool cannot be previewed (it would reach outside the one transaction), or null.
        /// Checked before anything runs; the answer is dry_run_unsupported.
        /// </summary>
        public static string Unsupported(ToolDef def, Args args)
        {
            if (def == null || !def.Preview) return null;
            if (HasKey(args.ToDictionary(), "block_file", 0))
                return "block_file imports another drawing into this one (Database.Insert), which a preview cannot roll back for sure";
            if (def.Name == "set_layer")
            {
                if (args.Bool("make_current", false)) return "make_current changes the drawing setting CLAYER";
                if (args.Has("linetype")) return "linetype may load a linetype from a .lin file";
            }
            return null;
        }

        static bool HasKey(object value, string key, int depth)
        {
            if (depth > 16 || value == null) return false;
            if (value is IDictionary<string, object> d)
            {
                foreach (KeyValuePair<string, object> kv in d)
                {
                    if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value != null && Convert.ToString(kv.Value, CultureInfo.InvariantCulture).Length > 0)
                        return true;
                    if (HasKey(kv.Value, key, depth + 1)) return true;
                }
                return false;
            }
            if (value is IEnumerable list && !(value is string))
                foreach (object item in list)
                    if (HasKey(item, key, depth + 1)) return true;
            return false;
        }

        // ---------------------------------------------------------------- drawing key and state (main thread)

        /// <summary>What identifies a drawing in this AutoCAD: its full path, or its name while it was never saved.</summary>
        public static string DocKey(string filePath, string name) => string.IsNullOrEmpty(filePath) ? "unsaved:" + (name ?? "") : filePath;

        /// <summary>The Database events of one drawing feed its change counter.</summary>
        sealed class Watch
        {
            public Database Db;
            public Document Doc;
            public string Key;
        }

        static readonly List<Watch> Watched = new List<Watch>();
        /// <summary>The drawing a dry run is working in: its events (the run and the abort) are not changes.</summary>
        static Database _quiet;

        /// <summary>The drawing's state now ("generation:changes"); starts watching it the first time.</summary>
        static string StateOf(Database db, Document doc, string key)
        {
            Watch w = null;
            foreach (Watch x in Watched.ToList())
            {
                bool gone;
                try { gone = x.Db.IsDisposed; }
                catch (Exception) { gone = true; }
                if (gone)
                {
                    Unwatch(x, true);
                    continue;
                }
                if (ReferenceEquals(x.Db, db)) w = x;
                else if (string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)) Unwatch(x, true);   // the same file, opened again
            }
            if (w != null && !string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                Unwatch(w, true);   // saved under another name
                w = null;
            }
            if (w == null)
            {
                w = new Watch { Db = db, Doc = doc, Key = key };
                db.ObjectAppended += OnObjectChanged;
                db.ObjectModified += OnObjectChanged;
                db.ObjectErased += OnObjectErased;
                if (doc != null) doc.CommandEnded += OnCommandEnded;
                Watched.Add(w);
            }
            return Docs.Current(key);
        }

        static void Unwatch(Watch w, bool forget)
        {
            Watched.Remove(w);
            try
            {
                if (!w.Db.IsDisposed)
                {
                    w.Db.ObjectAppended -= OnObjectChanged;
                    w.Db.ObjectModified -= OnObjectChanged;
                    w.Db.ObjectErased -= OnObjectErased;
                }
                if (w.Doc != null) w.Doc.CommandEnded -= OnCommandEnded;
            }
            catch (Exception ex) { Log.Error("preview unwatch: " + ex.Message); }
            if (forget)
            {
                Tokens.ForgetDocument(w.Key);
                Docs.Forget(w.Key);
            }
        }

        static void Changed(Database db)
        {
            try
            {
                if (db == null || ReferenceEquals(db, _quiet)) return;
                foreach (Watch w in Watched)
                    if (ReferenceEquals(w.Db, db)) Docs.Changed(w.Key);
            }
            catch (Exception ex) { Log.Error("preview changed: " + ex.Message); }
        }

        static void OnObjectChanged(object sender, ObjectEventArgs e) => Changed(sender as Database);

        static void OnObjectErased(object sender, ObjectErasedEventArgs e) => Changed(sender as Database);

        /// <summary>U / UNDO / REDO / MREDO: the drawing went back or forward, whatever events it raised.</summary>
        static void OnCommandEnded(object sender, CommandEventArgs e)
        {
            try
            {
                string cmd = (e.GlobalCommandName ?? "").Trim().TrimStart('_', '.').ToUpperInvariant();
                if (cmd == "U" || cmd == "UNDO" || cmd == "REDO" || cmd == "MREDO") Changed((sender as Document)?.Database);
            }
            catch (Exception ex) { Log.Error("preview undo: " + ex.Message); }
        }

        /// <summary>A drawing closes (Entry.OnDocumentToBeDestroyed): its tokens end; reopened, it starts a new generation.</summary>
        public static void OnClosing(Document doc)
        {
            try
            {
                if (doc == null) return;
                foreach (Watch w in Watched.Where(x => ReferenceEquals(x.Doc, doc) || ReferenceEquals(x.Db, doc.Database)).ToList()) Unwatch(w, true);
            }
            catch (Exception ex) { Log.Error("preview close: " + ex.Message); }
        }

        /// <summary>The server stops (Entry.Stop): no event handlers left behind; tokens end with the process anyway.</summary>
        public static void StopAll()
        {
            foreach (Watch w in Watched.ToList()) Unwatch(w, true);
        }

        // ---------------------------------------------------------------- what a transaction touched

        /// <summary>Objects appended / modified / erased while a call runs (events), next to what the transaction itself holds.</summary>
        sealed class Touched : IDisposable
        {
            readonly Database _db;
            public readonly HashSet<ObjectId> Added = new HashSet<ObjectId>(), Modified = new HashSet<ObjectId>(), Deleted = new HashSet<ObjectId>();

            public Touched(Database db)
            {
                _db = db;
                db.ObjectAppended += OnAppended;
                db.ObjectModified += OnModified;
                db.ObjectErased += OnErased;
            }

            void OnAppended(object sender, ObjectEventArgs e)
            {
                try { Added.Add(e.DBObject.ObjectId); }
                catch (Exception) { }
            }

            void OnModified(object sender, ObjectEventArgs e)
            {
                try { Modified.Add(e.DBObject.ObjectId); }
                catch (Exception) { }
            }

            void OnErased(object sender, ObjectErasedEventArgs e)
            {
                try
                {
                    ObjectId id = e.DBObject.ObjectId;
                    if (e.Erased)
                    {
                        if (!Added.Remove(id)) Deleted.Add(id);
                        Modified.Remove(id);
                    }
                    else Deleted.Remove(id);
                }
                catch (Exception) { }
            }

            /// <summary>Adds what the transaction holds: new, erased and modified objects (main source; the events add what it misses).</summary>
            public void Collect(Transaction tr)
            {
                foreach (DBObject o in tr.GetAllObjects())
                {
                    try
                    {
                        ObjectId id = o.ObjectId;
                        if (id.IsNull) continue;
                        if (o.IsNewObject)
                        {
                            if (o.IsErased) Added.Remove(id);
                            else Added.Add(id);
                        }
                        else if (o.IsErased) Deleted.Add(id);
                        else if (o.IsModified || o.IsWriteEnabled) Modified.Add(id);
                    }
                    catch (Exception) { /* an object in a state that cannot be read: the events may still have it */ }
                }
                Modified.ExceptWith(Added);
                Modified.ExceptWith(Deleted);
                Deleted.ExceptWith(Added);
            }

            public void Dispose()
            {
                try
                {
                    if (_db.IsDisposed) return;
                    _db.ObjectAppended -= OnAppended;
                    _db.ObjectModified -= OnModified;
                    _db.ObjectErased -= OnErased;
                }
                catch (Exception ex) { Log.Error("preview capture: " + ex.Message); }
            }
        }

        /// <summary>Result keys of a real run and what the tools' own report-only dry_run called them (replace_text, purge).</summary>
        static readonly Dictionary<string, string> OwnDryRunWords = new Dictionary<string, string>
        {
            ["changed_entities"] = "would_change_entities",
            ["purged"] = "would_purge",
        };

        /// <summary>What a token keeps for its apply: the reviewed rows, the handles they touch, and the counts.</summary>
        sealed class Stored
        {
            public List<Dictionary<string, object>> Rows;
            public List<string> Touched;
            public string Fingerprint;
            public int Created, Modified, Deleted;
        }

        // ---------------------------------------------------------------- dry run

        /// <summary>
        /// Runs the call in its transaction, reads what it did, aborts. ctx: the target drawing with the document locked (Rpc.Execute).
        /// Returns the tool's result plus the contract fields.
        /// </summary>
        public static object DryRun(ToolContext ctx, ToolDef def, Args args, string argsHash, string key, string title)
        {
            Database db = ctx.Db;
            string state = StateOf(db, ctx.Doc, key);   // before the run: a leaked event can only make the token stale, never wrong
            object result = null;
            bool blocked = false;
            var errors = new List<object>();
            var created = new List<Dictionary<string, object>>();
            var after = new Dictionary<ObjectId, Dictionary<string, Field>>();
            var deletedIds = new List<ObjectId>();
            Database quiet = _quiet;
            _quiet = db;
            try
            {
                using (var touched = new Touched(db))
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    try
                    {
                        ctx.Tr = tr;
                        try { result = def.Handler(ctx, args); }
                        catch (ToolError te) { blocked = true; errors.Add(Error(null, null, te.Message)); }
                        catch (AcRx.Exception ae) { blocked = true; errors.Add(Error(null, null, "AutoCAD error " + ae.ErrorStatus)); }

                        // the drawing as the call leaves it, read before the abort
                        touched.Collect(tr);
                        foreach (ObjectId id in touched.Added)
                        {
                            DBObject o = Open(tr, id);
                            if (o == null || !Shown(o)) continue;
                            created.Add(Row(o, tr, "exists", false, true));
                        }
                        foreach (ObjectId id in touched.Modified.Take(MaxCompared))
                        {
                            DBObject o = Open(tr, id);
                            if (o != null) after[id] = Fields(o, tr);
                        }
                        deletedIds.AddRange(touched.Deleted);
                    }
                    finally
                    {
                        ctx.Tr = null;
                        tr.Abort();
                    }
                }
            }
            finally
            {
                _quiet = quiet;
            }

            // the drawing as it is again: before values, and what the call erased
            var rows = new List<Dictionary<string, object>>();
            var touchedHandles = new List<string>();
            int modified = 0, deleted = 0;
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (KeyValuePair<ObjectId, Dictionary<string, Field>> kv in after)
                {
                    DBObject o = Open(tr, kv.Key);
                    if (o == null || !Shown(o)) continue;   // dictionaries and indexes AutoCAD updates on the side
                    Dictionary<string, Field> before = Fields(o, tr);
                    bool any = false;
                    foreach (KeyValuePair<string, Field> f in kv.Value)
                    {
                        before.TryGetValue(f.Key, out Field b);
                        if (b != null && b.Key == f.Value.Key) continue;
                        any = true;
                        rows.Add(Row(o, tr, f.Key, b?.Value, f.Value.Value));
                    }
                    foreach (KeyValuePair<string, Field> b in before)
                    {
                        if (kv.Value.ContainsKey(b.Key)) continue;
                        any = true;
                        rows.Add(Row(o, tr, b.Key, b.Value.Value, null));
                    }
                    if (!any) continue;
                    modified++;
                    touchedHandles.Add(kv.Key.Handle.ToString());
                }
                foreach (ObjectId id in deletedIds)
                {
                    DBObject o = Open(tr, id);
                    if (o == null || !Shown(o)) continue;
                    deleted++;
                    rows.Add(Row(o, tr, "exists", true, false));
                    touchedHandles.Add(id.Handle.ToString());
                }
                tr.Commit();
            }

            var answer = result as Dictionary<string, object> ?? new Dictionary<string, object>();
            if (result != null && !(result is Dictionary<string, object>)) answer["result"] = result;
            // replace_text and purge had a report-only dry_run of their own: keep the words it answered with
            foreach (KeyValuePair<string, string> kv in OwnDryRunWords)
                if (answer.TryGetValue(kv.Key, out object v) && !answer.ContainsKey(kv.Value))
                {
                    answer.Remove(kv.Key);
                    answer[kv.Value] = v;
                }
            errors.AddRange(Failed(answer));
            bool canApply = !blocked && result != null;
            List<Dictionary<string, object>> all = created.Concat(rows).ToList();
            PreviewTicket ticket = null;
            if (canApply)
            {
                string fingerprint = Fingerprint(db, touchedHandles);
                var stored = new Stored
                {
                    Rows = rows, Touched = touchedHandles, Fingerprint = fingerprint,
                    Created = created.Count, Modified = modified, Deleted = deleted,
                };
                ticket = Tokens.Issue(def.Name, argsHash, key, title, state + "#" + fingerprint, stored);
            }

            answer["dry_run"] = true;
            answer["tool"] = def.Name;
            answer["preview_fidelity"] = Fidelity;
            answer["changes"] = all.Take(MaxRows).Cast<object>().ToList();
            answer["changes_total"] = all.Count;
            answer["warnings"] = Warnings(answer);
            answer["errors"] = errors;
            answer["effects"] = Effects(created.Count, modified, deleted);
            answer["can_apply"] = canApply;
            answer["preview_token"] = ticket?.Token;
            answer["undo_name"] = UndoName(def);
            if (ticket != null) answer["expires_in_s"] = (int)Tokens.Ttl.TotalSeconds;
            answer["note"] = canApply
                ? "Nothing was changed. To apply exactly this, call the same tool with the same arguments and preview_token (once, within " +
                  (int)Tokens.Ttl.TotalMinutes + " min, while the drawing stays as it is). Handles of created objects are provisional."
                : "Nothing was changed, and this call cannot be applied as it is: see errors.";
            return answer;
        }

        // ---------------------------------------------------------------- apply

        /// <summary>
        /// Redeems the token, then runs the call through run (Rpc's transaction: handler, then commit) once. Refused with
        /// StalePreviewException before anything runs. onCommit: called with the transaction just before it commits.
        /// </summary>
        public static object Apply(ToolContext ctx, ToolDef def, string token, string argsHash, string key,
            Func<Action<Transaction>, object> run)
        {
            Database db = ctx.Db;
            string state = StateOf(db, ctx.Doc, key);
            // the fingerprint of the objects this preview touched, read now (unknown token: no fingerprint, refused below)
            PreviewTicket peek = Tokens.Peek(token);
            string fingerprint = peek?.Payload is Stored s0 && string.Equals(peek.DocKey, key, StringComparison.OrdinalIgnoreCase)
                ? Fingerprint(db, s0.Touched) : "";
            PreviewRefusal why = Tokens.Redeem(token, def.Name, argsHash, key, state + "#" + fingerprint, out PreviewTicket ticket);
            if (why != PreviewRefusal.None) throw new StalePreviewException(why, def.Name, ticket?.DocTitle ?? System.IO.Path.GetFileName(key));

            var created = new List<Dictionary<string, object>>();
            object result;
            using (var touched = new Touched(db))
            {
                result = run(tr =>
                {
                    touched.Collect(tr);
                    foreach (ObjectId id in touched.Added)
                    {
                        DBObject o = Open(tr, id);
                        if (o != null && Shown(o)) created.Add(Row(o, tr, "exists", false, true));
                    }
                });
            }

            var stored = ticket.Payload as Stored ?? new Stored { Rows = new List<Dictionary<string, object>>(), Touched = new List<string>() };
            List<Dictionary<string, object>> all = created.Concat(stored.Rows).ToList();
            var answer = result as Dictionary<string, object> ?? new Dictionary<string, object>();
            if (result != null && !(result is Dictionary<string, object>)) answer["result"] = result;
            answer["applied_preview"] = true;
            answer["preview_fidelity"] = Fidelity;
            answer["changes"] = all.Take(MaxRows).Cast<object>().ToList();
            answer["changes_total"] = all.Count;
            answer["warnings"] = Warnings(answer);
            answer["errors"] = Failed(answer);
            answer["effects"] = Effects(created.Count, stored.Modified, stored.Deleted);
            answer["undo_name"] = UndoName(def);
            answer["verify"] = Verify(db, stored, created.Count);
            return answer;
        }

        /// <summary>
        /// The name of the change in AutoCAD's undo list: the tool title.
        /// [ASSUMPTION: AutoCAD shows one undo step for the add-in's transaction; the name it shows there is not verified.]
        /// </summary>
        static string UndoName(ToolDef def) => "T3Lab: " + def.Title;

        /// <summary>After apply: every previewed row read again and compared with its "after" (K.3 rule 10).</summary>
        static Dictionary<string, object> Verify(Database db, Stored stored, int createdNow)
        {
            int checkedRows = 0, matched = 0;
            var mismatched = new List<object>();
            void Miss(string id, string field, object expected, object actual)
            {
                if (mismatched.Count < MaxMismatched)
                    mismatched.Add(new Dictionary<string, object> { ["id"] = id, ["field"] = field, ["expected"] = expected, ["actual"] = actual });
            }
            try
            {
                using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var cache = new Dictionary<string, Dictionary<string, Field>>(StringComparer.OrdinalIgnoreCase);
                    foreach (Dictionary<string, object> row in stored.Rows)
                    {
                        string id = row["id"] as string;
                        string field = row["field"] as string;
                        object expected = row["after"];
                        checkedRows++;
                        bool exists = Acad.TryId(db, id, out ObjectId oid);
                        if (field == "exists")
                        {
                            bool want = expected is bool b && b;
                            if (exists == want) matched++;
                            else Miss(id, field, want, exists);
                            continue;
                        }
                        if (!exists)
                        {
                            Miss(id, field, expected, null);
                            continue;
                        }
                        if (!cache.TryGetValue(id, out Dictionary<string, Field> now))
                        {
                            DBObject o = Open(tr, oid);
                            cache[id] = now = o == null ? new Dictionary<string, Field>() : Fields(o, tr);
                        }
                        now.TryGetValue(field, out Field f);
                        if (Json.Write(expected) == (f?.Key ?? Json.Write(null))) matched++;
                        else Miss(id, field, expected, f?.Value);
                    }
                    tr.Commit();
                }
                // created objects: the same number as the preview showed (their handles are new)
                checkedRows++;
                if (createdNow == stored.Created) matched++;
                else Miss(null, "created", stored.Created, createdNow);
            }
            catch (Exception ex)
            {
                Log.Error("preview verify: " + ex.Message);
                return new Dictionary<string, object>
                {
                    ["checked"] = checkedRows, ["matched"] = matched, ["mismatched"] = mismatched, ["outcome"] = "not_checked",
                };
            }
            return new Dictionary<string, object>
            {
                ["checked"] = checkedRows,
                ["matched"] = matched,
                ["mismatched"] = mismatched,
                ["outcome"] = checkedRows == 0 ? "not_checked" : matched == checkedRows ? "verified" : "partial",
            };
        }

        /// <summary>SHA-256 of the current values of these objects (by handle), "missing" for one that is gone.</summary>
        static string Fingerprint(Database db, List<string> handles)
        {
            var parts = new List<string> { "v1" };
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (string h in handles.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    DBObject o = Acad.TryId(db, h, out ObjectId id) ? Open(tr, id) : null;
                    if (o == null)
                    {
                        parts.Add(h + "=missing");
                        continue;
                    }
                    Dictionary<string, Field> f = Fields(o, tr);
                    parts.Add(h + "=" + string.Join(";", f.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + ":" + kv.Value.Key)));
                }
                tr.Commit();
            }
            return ArgsHash.Sha256Hex(string.Join("\n", parts));
        }

        // ---------------------------------------------------------------- rows

        static DBObject Open(Transaction tr, ObjectId id)
        {
            try
            {
                if (id.IsNull || !id.IsValid) return null;
                return tr.GetObject(id, OpenMode.ForRead, true);
            }
            catch (Exception) { return null; }
        }

        /// <summary>Objects a person would recognise in a change list (not the dictionaries and indexes AutoCAD keeps on the side).</summary>
        static bool Shown(DBObject o) =>
            o is Entity || o is SymbolTableRecord || o is Group || o is Xrecord || o is Layout;

        static Dictionary<string, object> Effects(int created, int modified, int deleted) =>
            new Dictionary<string, object> { ["created"] = created, ["modified"] = modified, ["deleted"] = deleted };

        static Dictionary<string, object> Row(DBObject o, Transaction tr, string field, object before, object after) =>
            new Dictionary<string, object>
            {
                ["id"] = Safe(() => o.ObjectId.Handle.ToString()),
                ["category"] = Category(o),
                ["name"] = NameOf(o, tr),
                ["field"] = field,
                ["before"] = before,
                ["after"] = after,
            };

        static Dictionary<string, object> Error(string id, string field, string message) =>
            new Dictionary<string, object> { ["id"] = id, ["field"] = field, ["message"] = message };

        /// <summary>The DXF name (LINE, INSERT, LAYER), else the class name.</summary>
        static string Category(DBObject o)
        {
            string dxf = Safe(() => o.GetRXClass()?.DxfName);
            return string.IsNullOrEmpty(dxf) ? o.GetType().Name : dxf;
        }

        static string NameOf(DBObject o, Transaction tr)
        {
            try
            {
                switch (o)
                {
                    case SymbolTableRecord r: return r.Name;
                    case Group g: return g.Name;
                    case Layout l: return l.LayoutName;
                    case AttributeReference ar: return ar.Tag;
                    case BlockReference br: return Acad.EffectiveName(br, tr);
                    case DBText t: return Clip(t.TextString);
                    case MText m: return Clip(m.Text);
                    case Entity e: return e.Layer;
                    default: return null;
                }
            }
            catch (Exception) { return null; }
        }

        static string Clip(string s) => s == null ? null : s.Length <= 40 ? s : s.Substring(0, 39) + "…";

        /// <summary>Per-object failures a tool reports in its result ("errors" / "results" rows with an error), as errors.</summary>
        static List<object> Failed(Dictionary<string, object> result)
        {
            var list = new List<object>();
            foreach (string key in new[] { "errors", "results", "failed" })
            {
                if (!result.TryGetValue(key, out object f) || !(f is IEnumerable items) || f is string) continue;
                foreach (object item in items)
                {
                    if (!(item is Dictionary<string, object> d)) continue;
                    d.TryGetValue("error", out object m);
                    if (m == null) d.TryGetValue("message", out m);
                    if (m == null) continue;
                    d.TryGetValue("handle", out object h);
                    if (h == null) d.TryGetValue("id", out h);
                    d.TryGetValue("field", out object field);
                    list.Add(Error(h == null ? null : Convert.ToString(h, CultureInfo.InvariantCulture), field as string,
                        Convert.ToString(m, CultureInfo.InvariantCulture)));
                }
            }
            return list;
        }

        /// <summary>Warnings a tool reports in its result (text, or "skipped ..." counts), as {message, ids}.</summary>
        static List<object> Warnings(Dictionary<string, object> result)
        {
            var list = new List<object>();
            if (result.TryGetValue("warnings", out object w) && w is IEnumerable items && !(w is string))
                foreach (object item in items)
                    if (item is string s) list.Add(new Dictionary<string, object> { ["message"] = s, ["ids"] = new List<object>() });
            foreach (KeyValuePair<string, object> kv in result)
                if (kv.Key.StartsWith("skipped", StringComparison.Ordinal) && kv.Value != null && !(kv.Value is bool b && !b))
                    list.Add(new Dictionary<string, object>
                    {
                        ["message"] = kv.Key.Replace('_', ' ') + ": " + Json.Write(kv.Value),
                        ["ids"] = new List<object>(),
                    });
            return list;
        }

        static string Safe(Func<string> get)
        {
            try { return get(); }
            catch (Exception) { return null; }
        }

        // ---------------------------------------------------------------- object values

        /// <summary>One value of an object as the change list shows it; Key compares two of them.</summary>
        sealed class Field
        {
            public object Value;
            public string Key;
        }

        /// <summary>
        /// The values a change list shows: common entity properties (layer, color, linetype, lineweight), text, the geometry of
        /// common entities, the extents of any entity, layer / block / group / xrecord / dictionary values, and xdata.
        /// Numbers rounded as in tool results (Geo.R, 4 decimals); angles in degrees.
        /// </summary>
        static Dictionary<string, Field> Fields(DBObject o, Transaction tr)
        {
            var d = new Dictionary<string, Field>(StringComparer.Ordinal);
            void Add(string name, Func<object> get)
            {
                if (d.ContainsKey(name)) return;
                try
                {
                    object v = get();
                    d[name] = new Field { Value = v, Key = Json.Write(v) };
                }
                catch (Exception) { /* not readable on this object */ }
            }

            switch (o)
            {
                case Entity e:
                    Add("Layer", () => e.Layer);
                    Add("Color", () => Acad.ColorOf(e.Color));
                    Add("Linetype", () => e.Linetype);
                    Add("Lineweight", () => Acad.LineWeightOf(e.LineWeight));
                    Add("Visible", () => e.Visible);
                    switch (e)
                    {
                        case Line l:
                            Add("Start", () => Geo.P(l.StartPoint));
                            Add("End", () => Geo.P(l.EndPoint));
                            break;
                        case Arc a:
                            Add("Center", () => Geo.P(a.Center));
                            Add("Radius", () => Geo.R(a.Radius));
                            Add("Start angle", () => Geo.Deg(a.StartAngle));
                            Add("End angle", () => Geo.Deg(a.EndAngle));
                            break;
                        case Circle c:
                            Add("Center", () => Geo.P(c.Center));
                            Add("Radius", () => Geo.R(c.Radius));
                            break;
                        case Polyline pl:
                            Add("Vertices", () => Enumerable.Range(0, Math.Min(pl.NumberOfVertices, 500)).Select(i => Geo.P(pl.GetPoint2dAt(i))).ToList());
                            Add("Closed", () => pl.Closed);
                            Add("Elevation", () => Geo.R(pl.Elevation));
                            break;
                        case Table tb:   // a Table is a BlockReference: before it
                            Add("Cells", () =>
                            {
                                var cells = new List<object>();
                                for (int r = 0; r < tb.Rows.Count && cells.Count < 500; r++)
                                    for (int c = 0; c < tb.Columns.Count && cells.Count < 500; c++)
                                        cells.Add(tb.Cells[r, c].TextString ?? "");
                                return cells;
                            });
                            Add("Position", () => Geo.P(tb.Position));
                            break;
                        case BlockReference br:
                            Add("Block", () => Acad.EffectiveName(br, tr));
                            Add("Position", () => Geo.P(br.Position));
                            Add("Rotation", () => Geo.Deg(br.Rotation));
                            Add("Scale", () => new object[] { Geo.R(br.ScaleFactors.X), Geo.R(br.ScaleFactors.Y), Geo.R(br.ScaleFactors.Z) });
                            break;
                        case AttributeReference ar:   // an AttributeReference is a DBText: before it
                            Add("Tag", () => ar.Tag);
                            Add("Text", () => ar.TextString);
                            Add("Position", () => Geo.P(Acad.TextPoint(ar)));
                            break;
                        case DBText t:
                            Add("Text", () => t.TextString);
                            Add("Position", () => Geo.P(Acad.TextPoint(t)));
                            Add("Height", () => Geo.R(t.Height));
                            Add("Rotation", () => Geo.Deg(t.Rotation));
                            Add("Style", () => t.TextStyleName);
                            break;
                        case MText m:
                            Add("Text", () => m.Contents);
                            Add("Position", () => Geo.P(m.Location));
                            Add("Height", () => Geo.R(m.TextHeight));
                            Add("Width", () => Geo.R(m.Width));
                            Add("Rotation", () => Geo.Deg(m.Rotation));
                            break;
                        case Dimension dim:
                            Add("Text", () => dim.DimensionText);
                            break;
                        case MLeader ml:
                            Add("Text", () =>
                            {
                                if (ml.ContentType != ContentType.MTextContent) return null;
                                using (MText copy = ml.MText) return copy?.Contents;   // a new copy on every read
                            });
                            break;
                        case Hatch h:
                            Add("Pattern", () => h.PatternName);
                            Add("Area", () => Geo.R(h.Area));
                            break;
                    }
                    Add("Extents", () => Geo.Box(e));
                    break;
                case LayerTableRecord layer:
                    Add("Name", () => layer.Name);
                    Add("Color", () => Acad.ColorOf(layer.Color));
                    Add("On", () => !layer.IsOff);
                    Add("Frozen", () => layer.IsFrozen);
                    Add("Locked", () => layer.IsLocked);
                    Add("Plot", () => layer.IsPlottable);
                    Add("Lineweight", () => Acad.LineWeightOf(layer.LineWeight));
                    Add("Linetype", () => (tr.GetObject(layer.LinetypeObjectId, OpenMode.ForRead) as LinetypeTableRecord)?.Name);
                    Add("Description", () => layer.Description);
                    break;
                case BlockTableRecord btr:
                    Add("Name", () => btr.Name);
                    Add("Origin", () => Geo.P(btr.Origin));
                    Add("Comments", () => btr.Comments);
                    // model / paper space change with every entity drawn in them: those changes are the entities' own rows
                    if (!btr.IsLayout) Add("Entities", () => btr.Cast<ObjectId>().Count());
                    break;
                case SymbolTableRecord str:
                    Add("Name", () => str.Name);
                    break;
                case Group g:
                    Add("Name", () => g.Name);
                    Add("Description", () => g.Description);
                    Add("Selectable", () => g.Selectable);
                    Add("Entities", () => g.GetAllEntityIds().Select(x => (object)x.Handle.ToString()).Take(500).ToList());
                    break;
                case Xrecord x:
                    Add("Data", () => Values(x.Data));
                    break;
                case DBDictionary dict:
                    Add("Entries", () => dict.Cast<DBDictionaryEntry>().Select(en => en.Key).OrderBy(k => k, StringComparer.Ordinal).Take(500).Cast<object>().ToList());
                    break;
            }
            Add("XData", () =>
            {
                using (ResultBuffer rb = o.XData) return rb == null ? null : Values(rb);
            });
            if (d.TryGetValue("XData", out Field xd) && xd.Value == null) d.Remove("XData");
            return d;
        }

        /// <summary>A result buffer as [code, value] pairs (values as text, at most 500).</summary>
        static List<object> Values(ResultBuffer rb)
        {
            var list = new List<object>();
            if (rb == null) return list;
            foreach (TypedValue tv in rb)
            {
                if (list.Count >= 500) break;
                object v = tv.Value is ObjectId oid ? (object)oid.Handle.ToString() : Convert.ToString(tv.Value, CultureInfo.InvariantCulture);
                list.Add(new object[] { (int)tv.TypeCode, v });
            }
            return list;
        }
    }

    /// <summary>An apply whose preview_token cannot be used; nothing ran. Rpc answers stale_preview.</summary>
    internal sealed class StalePreviewException : Exception
    {
        public readonly PreviewRefusal Why;

        public StalePreviewException(PreviewRefusal why, string tool, string document) : base(Text(why, tool, document))
        {
            Why = why;
        }

        static string Text(PreviewRefusal why, string tool, string document)
        {
            switch (why)
            {
                case PreviewRefusal.DocumentChanged: return $"'{document}' changed since the preview of {tool}. Nothing was changed.";
                case PreviewRefusal.ArgumentsChanged: return $"The arguments differ from the preview of {tool}. Nothing was changed.";
                case PreviewRefusal.ToolMismatch: return $"This preview_token is for another tool, not {tool}. Nothing was changed.";
                case PreviewRefusal.DocumentMismatch: return $"This preview_token is for another drawing, not '{document}'. Nothing was changed.";
                case PreviewRefusal.Expired: return $"The preview of {tool} expired. Nothing was changed.";
                case PreviewRefusal.Used: return "This preview_token was already used (a token applies once). Nothing was changed.";
                default: return "Unknown preview_token (AutoCAD or the add-in may have restarted since the preview). Nothing was changed.";
            }
        }
    }

    /// <summary>dry_run / preview_token on a call that has no review before apply; nothing ran. Rpc answers dry_run_unsupported.</summary>
    internal sealed class PreviewUnsupportedException : Exception
    {
        public PreviewUnsupportedException(string message) : base(message) { }
    }
}
