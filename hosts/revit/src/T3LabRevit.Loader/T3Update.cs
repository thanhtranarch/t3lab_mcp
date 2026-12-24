using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace T3LabRevit.Loader
{
    /// <summary>
    /// The Update button of T3Lab Revit MCP and T3Lab CAD MCP (same file in both repos, other namespace). The check, the version
    /// compare, the download and the install are t3lab_update.py in the data folder (shared by every T3Lab MCP, tests/test_update.py);
    /// this file runs it and reads its key=value lines (state, installed, latest, installable, page, headline, plan). The add-in
    /// asks the user, and only after Yes starts "--install --expect=&lt;that version&gt;" in a console window the user can read.
    /// </summary>
    internal static class T3Update
    {
        const string Script = "t3lab_update.py";
        const int CheckMs = 15000;    // the check's own HTTP timeout is 5 s; Python's start on a cold PC can take a few more

        /// <summary>t3lab_update.py --check --lines, or null and why (no Python, no updater, no answer).</summary>
        internal static Dictionary<string, string> Check(string python, string dataDir, string host, out string why)
        {
            why = null;
            string script = Path.Combine(dataDir, Script);
            if (!File.Exists(script)) { why = "the updater is missing, install again"; return null; }
            if (python == null) { why = "no Python 3 found"; return null; }
            string output = Run(ConsolePython(python), $"-I \"{script}\" --host={host} --check --lines", CheckMs);
            Dictionary<string, string> info = output == null ? null : Parse(output);
            if (info == null || !info.ContainsKey("state")) { why = "no answer from the updater"; return null; }
            return info;
        }

        /// <summary>"key=value" lines -> dictionary (the value may hold '=').</summary>
        internal static Dictionary<string, string> Parse(string text)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int eq = line.IndexOf('=');
                if (eq > 0) d[line.Substring(0, eq)] = line.Substring(eq + 1);
            }
            return d;
        }

        internal static string Get(Dictionary<string, string> info, string key) =>
            info != null && info.TryGetValue(key, out string v) ? v : "";

        /// <summary>1.2.3: digits and dots only, so it can go on a command line as it is.</summary>
        internal static bool IsVersion(string v) =>
            !string.IsNullOrEmpty(v) && v.Length < 20 && v.All(c => char.IsDigit(c) || c == '.') && v.Count(c => c == '.') == 2;

        /// <summary>The repo's own release page on github.com, the only page the button opens.</summary>
        internal static bool PageOk(string url, string repo) =>
            url != null && url.StartsWith("https://github.com/thanhtranarch/" + repo + "/releases", StringComparison.Ordinal) &&
            url.IndexOfAny(new[] { '"', ' ', '\\', '\r', '\n' }) < 0;

        /// <summary>After the user's Yes: download and install in a console window (python.exe); it says Done or why not.</summary>
        internal static void Install(string python, string dataDir, string host, string version, string extra = "")
        {
            if (!IsVersion(version)) throw new ArgumentException("not a version: " + version);
            string script = Path.Combine(dataDir, Script);
            Process.Start(new ProcessStartInfo(ConsolePython(python), $"-I \"{script}\" --host={host} --install --expect={version} --pause{extra}")
            {
                UseShellExecute = true,
            });
        }

        internal static void OpenPage(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

        static string ConsolePython(string python) =>
            python.EndsWith("pythonw.exe", StringComparison.OrdinalIgnoreCase) ? python.Substring(0, python.Length - 11) + "python.exe" : python;

        /// <summary>All of a short command's output, or null (ms at most: this runs on the host's main thread).</summary>
        static string Run(string exe, string args, int ms)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo(exe, args)
                       {
                           UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                       }))
                {
                    if (p == null) return null;
                    var read = p.StandardOutput.ReadToEndAsync();
                    p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(ms))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    return read.Wait(2000) && p.ExitCode == 0 ? read.Result : null;
                }
            }
            catch (Exception) { return null; }
        }
    }
}
