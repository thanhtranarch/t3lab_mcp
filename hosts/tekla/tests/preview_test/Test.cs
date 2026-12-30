// Review before apply and wire protocol 1 without Tekla: canonical argument hash, fingerprint of the touched objects,
// preview tokens (single use, expiry, bound to tool / arguments / model / fingerprint, capacity), the verify check and the
// auth token, Show on model, the code behind a macro name. dotnet run --project tests/preview_test   (exit code = number of failures)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using T3LabTekla.Agent;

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

    static List<KeyValuePair<string, object>> F(params object[] kv)
    {
        var l = new List<KeyValuePair<string, object>>();
        for (int i = 0; i < kv.Length; i += 2) l.Add(new KeyValuePair<string, object>((string)kv[i], kv[i + 1]));
        return l;
    }

    static int Main()
    {
        // 1 argument hash: key order, key case, nulls, the preview switches and the instance pin do not matter; values do
        string h = ArgsHash.Of(D("ids", new object[] { 1001, 1002 }, "properties", D("COMMENT", "Checked", "LOT", 3)));
        Check(Regex.IsMatch(h, "^[0-9a-f]{64}$"), "hash is 64 hex");
        Check(h == ArgsHash.Of(D("PROPERTIES", D("lot", 3L, "comment", "Checked"), "Ids", new List<object> { 1001L, 1002L })),
            "same hash: other key order and case, list type, int vs long");
        Check(h == ArgsHash.Of(D("ids", new object[] { 1001, 1002 }, "properties", D("COMMENT", "Checked", "LOT", 3),
            "dry_run", true, "preview_token", "pv1:x", "tekla_port", 48930, "phase", null)), "same hash: dry_run, preview_token, tekla_port and nulls left out");
        Check(h != ArgsHash.Of(D("ids", new object[] { 1002, 1001 }, "properties", D("COMMENT", "Checked", "LOT", 3))), "list order matters");
        Check(h != ArgsHash.Of(D("ids", new object[] { 1001, 1002 }, "properties", D("COMMENT", "Checked", "LOT", 4))), "a value matters");
        Check(ArgsHash.Of(D("x", 1)) == ArgsHash.Of(D("x", 1.0m)) && ArgsHash.Of(D("x", 1.5)) == ArgsHash.Of(D("x", 1.50m)), "1 = 1.0, 1.5 = 1.50");
        Check(ArgsHash.Of(D("x", 1)) != ArgsHash.Of(D("x", "1")), "number 1 differs from text 1");
        Check(ArgsHash.Canonical(D("b", 2, "a", "q\"\\\n")) == "{\"a\":\"q\\\"\\\\\\u000a\",\"b\":2}", "canonical text: sorted, escaped");
        // the vector of t3lab_mcp-revit tests/preview_test, and of tests/mock_tekla.py canonical(): one hash in C# and Python
        Check(ArgsHash.Of(D("element_ids", new object[] { 1001, 1002 }, "values", D("Comments", "Checked", "Mark", "A"), "dry_run", true))
            == "8d010fd71c02f51297eaaae603596d356888053d4392326e37ed852c862a16d6", "shared test vector (C# = Python mock = Revit)");

        // 2 fingerprint of the touched objects
        string f0 = Fingerprint.Of(@"C:\Models\Hall", F(Fingerprint.Key("1001/g1", "phase"), 1, Fingerprint.Key("1002/g2", "phase"), 2));
        Check(Regex.IsMatch(f0, "^[0-9a-f]{64}$"), "fingerprint is 64 hex");
        Check(f0 == Fingerprint.Of(@"c:\models\HALL", F(Fingerprint.Key("1002/g2", "phase"), 2, Fingerprint.Key("1001/g1", "phase"), 1.0)),
            "same fingerprint: other order, model key case, 1 = 1.0");
        Check(f0 != Fingerprint.Of(@"C:\Models\Hall", F(Fingerprint.Key("1001/g1", "phase"), 1, Fingerprint.Key("1002/g2", "phase"), 3)), "a before value matters");
        Check(f0 != Fingerprint.Of(@"C:\Models\Other", F(Fingerprint.Key("1001/g1", "phase"), 1, Fingerprint.Key("1002/g2", "phase"), 2)), "the model matters");
        Check(f0 != Fingerprint.Of(@"C:\Models\Hall", F(Fingerprint.Key("1001/g9", "phase"), 1, Fingerprint.Key("1002/g2", "phase"), 2)),
            "another object under the same id (other GUID) matters");
        Check(Fingerprint.Of("m", F(Fingerprint.Key("1", "LOT"), null)) != Fingerprint.Of("m", F(Fingerprint.Key("1", "LOT"), "")), "unset differs from empty text");

        // 3 tokens
        DateTime now = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var store = new PreviewTokens(TimeSpan.FromMinutes(15), 3, () => now);
        string state = f0;
        PreviewTicket t = store.Issue("set_phase", h, "m", "Hall", state, "plan");
        Check(Regex.IsMatch(t.Token, "^pv1:[0-9a-f]{64}$"), "token is pv1: + 64 hex (the Harness checks this shape)");
        Check(t.Token != store.Issue("set_phase", h, "m", "Hall", state, null).Token, "tokens are random, never the same twice");
        Check(store.Redeem(t.Token, "set_phase", h, "m", state, out PreviewTicket got) == PreviewRefusal.None && (string)got.Payload == "plan",
            "apply with the same tool, arguments, model and fingerprint: accepted");
        Check(store.Redeem(t.Token, "set_phase", h, "m", state, out _) == PreviewRefusal.Used, "single use: second apply refused (already_used)");
        Check(store.Redeem("pv1:" + new string('0', 64), "set_phase", h, "m", state, out _) == PreviewRefusal.Unknown, "unknown token refused");
        Check(store.Redeem(null, "set_phase", h, "m", state, out _) == PreviewRefusal.Unknown, "missing token refused");
        t = store.Issue("set_phase", h, "m", "Hall", state, null);
        Check(store.Redeem(t.Token, "delete_objects", h, "m", state, out _) == PreviewRefusal.ToolMismatch, "other tool refused");
        Check(store.Redeem(t.Token, "set_phase", h, "m", state, out _) == PreviewRefusal.Used, "a refused token is spent too");
        t = store.Issue("set_phase", h, "m", "Hall", state, null);
        Check(store.Redeem(t.Token, "set_phase", "0" + h.Substring(1), "m", state, out _) == PreviewRefusal.ArgumentsChanged, "other arguments refused");
        t = store.Issue("set_phase", h, "m", "Hall", state, null);
        Check(store.Redeem(t.Token, "set_phase", h, "other", state, out _) == PreviewRefusal.DocumentMismatch, "other model refused");
        t = store.Issue("set_phase", h, "m", "Hall", state, null);
        Check(store.Redeem(t.Token, "set_phase", h, "m", "unreadable: No object with id 1001", out _) == PreviewRefusal.DocumentChanged,
            "touched objects changed (or gone) since the preview: refused");
        t = store.Issue("set_phase", h, "m", "Hall", state, null);
        now = now.AddMinutes(15).AddSeconds(1);
        Check(store.Redeem(t.Token, "set_phase", h, "m", state, out _) == PreviewRefusal.Expired, "after 15 min: expired");
        var small = new PreviewTokens(TimeSpan.FromMinutes(15), 2, () => now);
        PreviewTicket a = small.Issue("x", h, "m", "m", state, null), b = small.Issue("x", h, "m", "m", state, null), c = small.Issue("x", h, "m", "m", state, null);
        Check(small.Count == 2 && small.Redeem(a.Token, "x", h, "m", state, out _) == PreviewRefusal.Unknown, "full store drops the oldest token");
        Check(small.Redeem(c.Token, "x", h, "m", state, out _) == PreviewRefusal.None, "newest still valid");
        Check(PreviewTokens.Reason(PreviewRefusal.DocumentChanged) == "model_changed" && PreviewTokens.Reason(PreviewRefusal.Used) == "already_used",
            "reason words (same as the Revit agent)");

        // 4 verify
        var v = new VerifyCheck();
        Check(v.Outcome == "not_checked", "nothing read: not_checked");
        v.Add("1001", "phase", 2, 2.0, true);
        v.Add("1002", "LOT", "A", "A", true);
        Check(v.Outcome == "verified" && (int)v.ToJson()["matched"] == 2, "all landed: verified");
        v.Add("1003", "exists", false, true, true);
        var j = v.ToJson();
        Check(v.Outcome == "partial" && (int)j["checked"] == 3 && ((List<object>)j["mismatched"]).Count == 1, "one did not land: partial, listed");
        var u = new VerifyCheck();
        u.Add("1", "phase", 2, null, false);
        Check(u.Outcome == "not_checked", "could not read any: not_checked");
        u.Add("2", "phase", 2, 2, true);
        Check(u.Outcome == "partial", "some unread: partial");

        // 5 wire protocol 1
        string dir = Path.Combine(Path.GetTempPath(), "t3lab_tk_auth_" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, Auth.TokenFileName);
        string tok = Auth.Start(file, false);
        Check(Auth.IsWellFormed(tok) && File.ReadAllText(file) == tok, "token written: 64 hex");
        Check(Auth.Check(tok) && Auth.Check(" " + tok + "\n") && !Auth.Check(tok.Substring(1)) && !Auth.Check(null) && !Auth.Check(5), "token check");
        Check(Auth.Start(file, true) == tok, "another agent runs: the token in the file stays");
        string tok2 = Auth.Start(file, false);
        Check(tok2 != tok && !Auth.Check(tok) && Auth.Check(tok2), "alone: a new token, the old one no longer works");
        File.WriteAllText(file, "junk");
        Check(Auth.Start(file, true) != "junk" && Auth.IsWellFormed(File.ReadAllText(file)), "a malformed file is replaced");
        Auth.Stop();
        Check(!Auth.Check(tok2), "stopped: nothing is accepted");
        Check(Auth.SameText("abc", "abc") && !Auth.SameText("abc", "abd") && !Auth.SameText("abc", "abcd"), "constant-time compare");
        try { Directory.Delete(dir, true); } catch (IOException) { }

        // 6 Show on model (Agent Cursors for Tekla): which objects, which colour
        Check(ShowOnModelPlan.ActionOf("create_beam") == "create" && ShowOnModelPlan.ActionOf("copy_objects") == "create" &&
              ShowOnModelPlan.ActionOf("move_objects") == "modify" && ShowOnModelPlan.ActionOf("set_phase") == "modify" &&
              ShowOnModelPlan.ActionOf("delete_objects") == null && ShowOnModelPlan.ActionOf("run_macro") == null, "show on model: action of a tool");
        Check(ShowOnModelPlan.Ids(D("id", 7, "guid", "g"), new[] { 1 }).SequenceEqual(new[] { 7 }), "show on model: an info row");
        Check(ShowOnModelPlan.Ids(D("created", new List<object> { 11, 12, 11 }), null).SequenceEqual(new[] { 11, 12 }), "show on model: created ids, once each");
        Check(ShowOnModelPlan.Ids(D("modified", 2, "objects", new List<object> { D("id", 5), D("id", 6) }), null).SequenceEqual(new[] { 5, 6 }),
              "show on model: changed rows");
        Check(ShowOnModelPlan.Ids(D("moved", 2), new[] { 3, 4 }).SequenceEqual(new[] { 3, 4 }), "show on model: a count answer shows the ids given");
        Check(ShowOnModelPlan.Ids(D("created", Enumerable.Range(1, 900).Cast<object>().ToList()), null).Count == ShowOnModelPlan.Max,
              "show on model: at most Max objects");

        // 7 run_macro: the file behind a macro name, its code and the hash the token is bound to
        string root = Path.Combine(Path.GetTempPath(), "t3lab_tk_macro_" + Guid.NewGuid().ToString("N"));
        string common = Path.Combine(root, "common", "macros"), firm = Path.Combine(root, "firm"), model = Path.Combine(root, "Hall");
        void Put(string text, params string[] at)
        {
            string p = Path.Combine(at);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, text);
        }
        Put("// chào", common, "modeling", "Hello.cs");
        Put("// drawing", common, "drawings", "Mark.cs");
        Put("// firm", firm, "modeling", "Twice.cs");
        Put("// model", model, "macros", "modeling", "Twice.cs");
        Put("binary", common, "modeling", "Hello.cs.dll");
        List<string> dirs = MacroSource.Folders("%XSDATADIR%/macros; " + firm + ";", n => n == "XSDATADIR" ? Path.Combine(root, "common") : null, model);
        Check(dirs.Count == 4 && dirs[1] == firm, "macro folders: both of XS_MACRO_DIRECTORY, %NAME% looked up, then the model's");
        List<MacroFile> hello = MacroSource.Find("Hello.cs", dirs);
        Check(hello.Count == 1 && hello[0].Code == "// chào" && !hello[0].Cut && Regex.IsMatch(hello[0].Sha256, "^[0-9a-f]{64}$"), "macro in the modeling folder: its code");
        Check(MacroSource.Find("Hello", dirs).Count == 1, "macro name without .cs");
        Check(MacroSource.Find(@"..\drawings\Mark.cs", dirs).Count == 1 && MacroSource.Find("Mark.cs", dirs).Count == 0, "drawing macro: ..\\drawings\\Name.cs only");
        Check(MacroSource.Find("Twice.cs", dirs).Count == 2, "one name in two folders: both are shown");
        Check(MacroSource.Find("Nope.cs", dirs).Count == 0 && MacroSource.Find("Hello.cs.dll", dirs).Count == 0 && MacroSource.Find("", dirs).Count == 0,
            "no source to show: nothing found");
        string s0 = Fingerprint.Of("m", MacroSource.State(hello));
        Check(s0 == Fingerprint.Of("m", MacroSource.State(MacroSource.Find("Hello.cs", dirs))), "same file, same state");
        Put(new string('x', MacroSource.MaxCode + 5), common, "modeling", "Hello.cs");
        MacroFile big = MacroSource.Find("Hello.cs", dirs)[0];
        Check(s0 != Fingerprint.Of("m", MacroSource.State(new[] { big })), "an edited file is another state");
        Check(big.Cut && big.Code.Contains("cut here"), "a long file says it is cut");
        string cut = big.Sha256;
        Put(new string('x', MacroSource.MaxCode + 4) + "y", common, "modeling", "Hello.cs");
        Check(cut != MacroSource.Find("Hello.cs", dirs)[0].Sha256, "a change past the cut counts too");
        try { Directory.Delete(root, true); } catch (IOException) { }

        Console.WriteLine(_fail == 0 ? "all ok" : _fail + " failure(s)");
        return _fail;
    }
}
