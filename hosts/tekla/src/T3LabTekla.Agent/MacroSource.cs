using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace T3LabTekla.Agent
{
    /// <summary>One macro file run_macro may start: where it is, its code as shown to the person, and the hash of all of it.</summary>
    internal sealed class MacroFile
    {
        public string Path, Code, Sha256;
        /// <summary>The code is longer than what is shown.</summary>
        public bool Cut;
    }

    /// <summary>
    /// Finds and reads the .cs file behind a macro name (no Tekla API: tests/preview_test runs it anywhere). Operation.RunMacro
    /// takes a name, not a path: "saved as *.cs files in the folder defined with the XS_MACRO_DIRECTORY variable", a drawing
    /// macro as ..\drawings\Name.cs, so names start in the modeling subfolder. The option holds up to two folders, and Tekla
    /// also keeps macros in the model folder. Which one Tekla takes when a name exists twice is not documented: every match
    /// is shown, and the token covers them all.
    /// </summary>
    internal static class MacroSource
    {
        public const int MaxCode = 60000;

        /// <summary>The macro folders: XS_MACRO_DIRECTORY (';' between folders, %NAME% looked up), then the model's own.</summary>
        public static List<string> Folders(string option, Func<string, string> lookup, string modelPath)
        {
            var folders = new List<string>();
            foreach (string part in (option ?? "").Split(';'))
            {
                string f = Regex.Replace(part.Trim().Trim('"'), "%([^%]+)%", m => lookup?.Invoke(m.Groups[1].Value) ?? m.Value);
                if (f.Length > 0) folders.Add(f);
            }
            if (!string.IsNullOrEmpty(modelPath))
            {
                folders.Add(Path.Combine(modelPath, "macros"));
                folders.Add(modelPath);
            }
            return folders;
        }

        /// <summary>Every file the name can mean, in folder order, each once. A name without .cs also matches Name.cs.</summary>
        public static List<MacroFile> Find(string name, IEnumerable<string> folders)
        {
            string rel = (name ?? "").Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var found = new List<MacroFile>();
            if (rel.Length == 0) return found;
            bool source = rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders)
                foreach (string sub in new[] { "modeling", "" })
                {
                    if (sub.Length == 0 && rel.StartsWith("..", StringComparison.Ordinal)) continue;     // relative to modeling only
                    string path;
                    try
                    {
                        if (!Path.IsPathRooted(folder)) continue;
                        path = Path.GetFullPath(Path.Combine(folder, sub, source ? rel : rel + ".cs"));
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { continue; }
                    if (tried.Add(path) && File.Exists(path)) found.Add(Read(path));
                }
            return found;
        }

        static MacroFile Read(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            string code;
            using (var reader = new StreamReader(new MemoryStream(bytes), true)) code = reader.ReadToEnd();
            var file = new MacroFile { Path = path, Code = code, Cut = code.Length > MaxCode };
            if (file.Cut) file.Code = code.Substring(0, MaxCode) + $"\n// ... cut here: {MaxCode} of {code.Length} characters shown";
            using (SHA256 sha = SHA256.Create()) file.Sha256 = ArgsHash.Hex(sha.ComputeHash(bytes));
            return file;
        }

        /// <summary>What the token is bound to: each file and the hash of its whole content.</summary>
        public static IEnumerable<KeyValuePair<string, object>> State(IEnumerable<MacroFile> files) =>
            files.Select(f => new KeyValuePair<string, object>(Fingerprint.Key(f.Path, "sha256"), f.Sha256));
    }
}
