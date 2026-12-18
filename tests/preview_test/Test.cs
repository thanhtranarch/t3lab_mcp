// Review before apply and wire protocol 1 without the host: canonical argument hash, drawing change counter, preview
// tokens (single use, expiry, bound to tool / arguments / drawing / drawing state, capacity, peek), and the auth token.
// The token store is the same code as T3Lab Revit MCP's (tests/preview_test there); "model" here is a drawing.
// dotnet run --project tests/preview_test   (exit code = number of failures)
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using T3LabCAD.Core;

static class Test
{
    static int _fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) _fail++; }

    static Dictionary<string, object> D(params object[] kv)
    {
        var d = new Dictionary<string, object>();
        for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
        return d;
    }

    static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>One listener that answers a health line with this text; true when Auth sees an instance of ours there.</summary>
    static bool FakeInstance(string reply)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        var server = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                using (var c = l.AcceptTcpClient())
                using (var reader = new StreamReader(c.GetStream()))
                using (var writer = new StreamWriter(c.GetStream()) { AutoFlush = true })
                {
                    reader.ReadLine();
                    writer.Write(reply + "\n");
                }
            }
            catch (Exception) { }
        });
        bool found = Auth.OtherInstanceAnswers(port, port, 2000);
        l.Stop();
        server.Wait(2000);
        return found;
    }

    static int Main()
    {
        // 1 argument hash: key order, key case, nulls, the preview switches and the pin do not matter; values do
        string h = ArgsHash.Of(D("element_ids", new object[] { 1001, 1002 }, "values", D("Comments", "Checked", "Mark", "A")));
        Check(Regex.IsMatch(h, "^[0-9a-f]{64}$"), "hash is 64 hex");
        Check(h == ArgsHash.Of(D("VALUES", D("mark", "A", "comments", "Checked"), "Element_Ids", new List<object> { 1001L, 1002L })),
            "same hash: other key order and case, list type, int vs long");
        Check(h == ArgsHash.Of(D("element_ids", new object[] { 1001, 1002 }, "values", D("Comments", "Checked", "Mark", "A"),
            "dry_run", true, "preview_token", "pv1:x", "autocad_document", "B.dwg", "target", null)), "same hash: dry_run, preview_token, autocad_document and nulls left out");
        Check(h != ArgsHash.Of(D("element_ids", new object[] { 1002, 1001 }, "values", D("Comments", "Checked", "Mark", "A"))), "list order matters");
        Check(h != ArgsHash.Of(D("element_ids", new object[] { 1001, 1002 }, "values", D("Comments", "Checked", "Mark", "B"))), "a value matters");
        Check(ArgsHash.Of(D("x", 1)) == ArgsHash.Of(D("x", 1.0m)) && ArgsHash.Of(D("x", 1.5)) == ArgsHash.Of(D("x", 1.50m)), "1 = 1.0, 1.5 = 1.50");
        Check(ArgsHash.Of(D("x", 1)) != ArgsHash.Of(D("x", "1")), "number 1 differs from text 1");
        Check(ArgsHash.Of(D("x", true)) != ArgsHash.Of(D("x", "true")), "true differs from text true");
        Check(ArgsHash.Canonical(D("b", 2, "a", "q\"\\\n")) == "{\"a\":\"q\\\"\\\\\\u000a\",\"b\":2}", "canonical text: sorted, escaped");
        // the same vector as tests/smoke_bridge.py checks against tests/mock_autocad.py canonical(): one hash in both languages
        Check(ArgsHash.Of(D("element_ids", new object[] { 1001, 1002 }, "values", D("Comments", "Checked", "Mark", "A"), "dry_run", true))
            == "8d010fd71c02f51297eaaae603596d356888053d4392326e37ed852c862a16d6", "shared test vector (C# = Python mock)");

        // 2 model state
        var docs = new DocStates();
        string s0 = docs.Current("C:\\m.dwg");
        Check(s0 == docs.Current("c:\\M.DWG"), "state stable, key case-insensitive");
        docs.Changed("C:\\m.dwg");
        Check(s0 != docs.Current("C:\\m.dwg"), "a change moves the state");
        string s1 = docs.Current("C:\\m.dwg");
        docs.Changed("C:\\other.dwg");
        Check(s1 == docs.Current("C:\\m.dwg"), "a change elsewhere does not");
        docs.Forget("C:\\m.dwg");
        Check(s1 != docs.Current("C:\\m.dwg") && s0 != docs.Current("C:\\m.dwg"), "closing and reopening starts a new generation");

        // 3 tokens
        DateTime now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var store = new PreviewTokens(TimeSpan.FromMinutes(15), 3, () => now);
        string state = docs.Current("m");
        PreviewTicket t = store.Issue("set_parameter", h, "m", "m.dwg", state, "rows");
        Check(Regex.IsMatch(t.Token, "^pv1:[0-9a-f]{64}$"), "token is pv1: + 64 hex (the Harness checks this shape)");
        Check(t.Token != store.Issue("set_parameter", h, "m", "m.dwg", state, null).Token, "tokens are random, never the same twice");
        Check(store.Redeem(t.Token, "set_parameter", h, "m", state, out PreviewTicket got) == PreviewRefusal.None && (string)got.Payload == "rows",
            "apply with the same tool, arguments, model and state: accepted, payload back");
        Check(store.Redeem(t.Token, "set_parameter", h, "m", state, out _) == PreviewRefusal.Used, "single use: second apply refused (already_used)");
        Check(store.Redeem("pv1:" + new string('0', 64), "set_parameter", h, "m", state, out _) == PreviewRefusal.Unknown, "unknown token refused");
        Check(store.Redeem(null, "set_parameter", h, "m", state, out _) == PreviewRefusal.Unknown, "missing token refused");

        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        Check(store.Redeem(t.Token, "delete_elements", h, "m", state, out _) == PreviewRefusal.ToolMismatch, "other tool refused");
        Check(store.Redeem(t.Token, "set_parameter", h, "m", state, out _) == PreviewRefusal.Used, "a refused token is spent too");
        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        Check(store.Redeem(t.Token, "set_parameter", "0" + h.Substring(1), "m", state, out _) == PreviewRefusal.ArgumentsChanged, "other arguments refused");
        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        Check(store.Redeem(t.Token, "set_parameter", h, "other", state, out _) == PreviewRefusal.DocumentMismatch, "other model refused");
        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        docs.Changed("m");
        Check(store.Redeem(t.Token, "set_parameter", h, "m", docs.Current("m"), out _) == PreviewRefusal.DocumentChanged, "model changed since the preview: refused");

        state = docs.Current("m");
        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        now = now.AddMinutes(15).AddSeconds(1);
        Check(store.Redeem(t.Token, "set_parameter", h, "m", state, out _) == PreviewRefusal.Expired, "after 15 min: expired");
        t = store.Issue("set_parameter", h, "m", "m.dwg", state, null);
        now = now.AddMinutes(16);
        store.Issue("set_parameter", h, "m", "m.dwg", state, null);   // sweeps the expired one
        Check(store.Redeem(t.Token, "set_parameter", h, "m", state, out _) == PreviewRefusal.Expired, "expired and swept: still says expired");

        // capacity: the oldest goes
        var small = new PreviewTokens(TimeSpan.FromMinutes(15), 2, () => now);
        PreviewTicket a = small.Issue("x", h, "m", "m", state, null), b = small.Issue("x", h, "m", "m", state, null), c = small.Issue("x", h, "m", "m", state, null);
        Check(small.Count == 2 && small.Redeem(a.Token, "x", h, "m", state, out _) == PreviewRefusal.Unknown, "full store drops the oldest token");
        Check(small.Redeem(c.Token, "x", h, "m", state, out _) == PreviewRefusal.None, "newest still valid");

        // closing a model drops its tokens
        PreviewTicket k = store.Issue("x", h, "closed", "closed.dwg", docs.Current("closed"), null);
        store.ForgetDocument("closed");
        Check(store.Redeem(k.Token, "x", h, "closed", docs.Current("closed"), out _) == PreviewRefusal.DocumentChanged, "model closed: its tokens are stale");

        Check(PreviewTokens.Reason(PreviewRefusal.DocumentChanged) == "model_changed" && PreviewTokens.Reason(PreviewRefusal.Used) == "already_used", "reason words");

        // peek: the ticket without spending it (an AutoCAD apply reads the fingerprint of the touched objects first)
        var ps = new PreviewTokens(TimeSpan.FromMinutes(15), 10, () => now);
        PreviewTicket pk = ps.Issue("x", h, "m", "m", state, "payload");
        Check(ps.Peek(pk.Token) != null && (string)ps.Peek(pk.Token).Payload == "payload", "peek returns the live ticket");
        Check(ps.Redeem(pk.Token, "x", h, "m", state, out _) == PreviewRefusal.None, "peek does not spend the token");
        Check(ps.Peek(pk.Token) == null && ps.Peek("pv1:nope") == null && ps.Peek(null) == null, "peek: spent, unknown and missing give null");
        pk = ps.Issue("x", h, "m", "m", state, null);
        now = now.AddMinutes(20);
        Check(ps.Peek(pk.Token) == null, "peek: expired gives null");

        // 4 wire protocol 1: the auth token
        string tok = Auth.NewToken();
        Check(Regex.IsMatch(tok, "^[0-9a-f]{64}$") && tok != Auth.NewToken(), "auth token: 64 hex, random");
        Check(Auth.IsWellFormed(tok) && !Auth.IsWellFormed("abc") && !Auth.IsWellFormed(new string('g', 64)) && !Auth.IsWellFormed(null), "auth token shape");
        Auth.Stop();
        Check(!Auth.Check(tok), "no token set: every request refused");
        Auth.UseForTest(tok);
        Check(Auth.Check(tok) && Auth.Check(" " + tok + "\n"), "right token accepted (surrounding spaces ignored)");
        Check(!Auth.Check(tok.Substring(1) + "0") && !Auth.Check(tok.ToUpperInvariant() + "x") && !Auth.Check("") && !Auth.Check(null) && !Auth.Check(42),
            "wrong, empty, missing or non-text token refused");
        Check(Auth.SameText("ab", "ab") && !Auth.SameText("ab", "abc") && !Auth.SameText("ab", "ac") && !Auth.SameText(null, "a"), "constant-time compare");
        string dir = Path.Combine(Path.GetTempPath(), "t3labcad_auth_" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "T3LabCAD", "auth_token");
        try
        {
            string first = Auth.Start(file, keepExisting: false);
            Check(File.ReadAllText(file) == first && Auth.Check(first), "start writes a new token to the file (folder created)");
            string kept = Auth.Start(file, keepExisting: true);
            Check(kept == first && File.ReadAllText(file) == first, "another window running: the token in the file stays");
            string fresh = Auth.Start(file, keepExisting: false);
            Check(fresh != first && File.ReadAllText(file) == fresh && !Auth.Check(first) && Auth.Check(fresh), "alone: a new token replaces the old one");
            File.WriteAllText(file, "garbage");
            string repaired = Auth.Start(file, keepExisting: true);
            Check(Auth.IsWellFormed(repaired) && File.ReadAllText(file) == repaired, "a malformed file is replaced even when keeping");
            Check(Directory.GetFiles(Path.GetDirectoryName(file)).Length == 1, "no temporary file left behind");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
            Auth.Stop();
        }
        Check(!Auth.OtherInstanceAnswers(1, 0), "empty port range: no other instance");
        Check(FakeInstance("{\"id\":0,\"result\":{\"app\":\"T3LabCAD\",\"protocol\":1}}"), "another T3LabCAD answers: token file kept");
        Check(!FakeInstance("{\"id\":0,\"result\":{\"app\":\"T3LabRevit\"}}"), "something else answers: not ours");
        int closed = FreePort();
        Check(!Auth.OtherInstanceAnswers(closed, closed), "closed port: no other instance");

        CursorLayoutCases();

        Console.WriteLine(_fail == 0 ? "all ok" : _fail + " failure(s)");
        return _fail;
    }

    /// <summary>Agent Cursors on the model: CursorLayout.Arrange gives what tests/cursor_layout_cases.json says (the same
    /// file the Python cursor_layout and the SketchUp T3Style.layout are checked against).</summary>
    static void CursorLayoutCases()
    {
        string path = null;
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null && path == null; dir = dir.Parent)
            {
                string p = Path.Combine(dir.FullName, "tests", "cursor_layout_cases.json");
                if (File.Exists(p)) path = p;
            }
        Check(path != null, "cursor layout: tests/cursor_layout_cases.json found");
        if (path == null) return;
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
        {
            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                string name = c.GetProperty("name").GetString();
                double perChar = c.GetProperty("chip_char_px").GetDouble();
                var items = new List<CursorLayout.Item>();
                foreach (var g in c.GetProperty("given").EnumerateArray())
                    items.Add(new CursorLayout.Item
                    {
                        Key = g.GetProperty("key").GetString(), Slot = g.GetProperty("slot").GetInt32(),
                        X = g.GetProperty("x").GetDouble(), Y = g.GetProperty("y").GetDouble(), TargetPx = g.GetProperty("target_px").GetDouble(),
                        FullW = g.GetProperty("full_w").GetDouble(), NameW = g.GetProperty("name_w").GetDouble(),
                    });
                List<CursorLayout.Chip> chips = CursorLayout.Arrange(items, c.GetProperty("view_w").GetDouble(), c.GetProperty("view_h").GetDouble(), t => t.Length * perChar);
                var want = c.GetProperty("expected");
                bool ok = true;
                foreach (var w in want.GetProperty("items").EnumerateArray())
                {
                    CursorLayout.Item it = items.FirstOrDefault(i => i.Key == w.GetProperty("key").GetString());
                    ok &= it != null && it.Level.ToString().ToLowerInvariant() == w.GetProperty("level").GetString()
                        && it.InChip == w.GetProperty("in_chip").GetBoolean() && it.Group == w.GetProperty("group").GetInt32()
                        && Near(it.DartDx, w, "dart_dx") && Near(it.DartDy, w, "dart_dy");
                    if (it != null && !it.InChip) ok &= Near(it.LabelX, w, "label_x") && Near(it.LabelY, w, "label_y") && Near(it.LabelW, w, "label_w");
                }
                var wantChips = want.GetProperty("chips").EnumerateArray().ToList();
                ok &= wantChips.Count == chips.Count;
                for (int i = 0; ok && i < chips.Count; i++)
                    ok &= Near(chips[i].X, wantChips[i], "x") && Near(chips[i].Y, wantChips[i], "y") && Near(chips[i].W, wantChips[i], "w")
                        && chips[i].Text == wantChips[i].GetProperty("text").GetString()
                        && string.Join(",", chips[i].Keys) == string.Join(",", wantChips[i].GetProperty("keys").EnumerateArray().Select(k => k.GetString()));
                Check(ok, "cursor layout: " + name);
            }
        }
    }

    static bool Near(double v, System.Text.Json.JsonElement e, string key) =>
        e.TryGetProperty(key, out var x) && x.ValueKind == System.Text.Json.JsonValueKind.Number && Math.Abs(v - x.GetDouble()) < 0.02;
}
