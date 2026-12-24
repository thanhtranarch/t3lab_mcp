using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace T3LabRevit.Loader
{
    /// <summary>Entry point Revit calls through T3LabRevit.addin: starts the MCP server and adds the T3Lab MCP panel to the Add-Ins tab.</summary>
    public sealed class LoaderApp : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            CoreHost.Uic = application;
            if (Settings.AutoStart)
            {
                try { CoreHost.Start(application); }
                catch (Exception ex) { Settings.StartError = CoreHost.Unwrap(ex).Message; }
            }
            try { T3Ribbon.Create(application); }
            catch (Exception) { /* the server still runs; the panel is a convenience */ }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try { CoreHost.Stop(); }
            catch { /* Revit is closing */ }
            return Result.Succeeded;
        }
    }

    /// <summary>%APPDATA%\T3LabRevit\autostart.off turns the start with Revit off.</summary>
    internal static class Settings
    {
        internal static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "T3LabRevit");   // add-ins from before the 1.0.0 fold: T3LabRevitMCP (install.ps1 moves it)
        static string OffFlag => Path.Combine(DataDir, "autostart.off");
        internal static string StartError;

        internal static bool AutoStart
        {
            get => !File.Exists(OffFlag);
            set
            {
                try
                {
                    if (value) { if (File.Exists(OffFlag)) File.Delete(OffFlag); }
                    else { Directory.CreateDirectory(DataDir); File.WriteAllText(OffFlag, "T3Lab Revit MCP does not start with Revit while this file exists."); }
                }
                catch { }
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class AgentCursorsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                if (!CoreHost.Running) CoreHost.Start(data.Application);
                string text = CoreHost.ToggleAgentCursors();
                if (!string.IsNullOrEmpty(text) && text.StartsWith("T3Lab Revit MCP is stopped", StringComparison.Ordinal))
                    CoreHost.Show("T3Lab Agent Cursors", text);
            }
            catch (Exception ex) { CoreHost.Show("T3Lab Agent Cursors", CoreHost.Unwrap(ex).Message); }
            return Result.Succeeded;
        }
    }

    /// <summary>
    /// Update (ribbon; Reload before, and Start of the old Start / Stop): a newer release on GitHub (t3lab_update.py, T3Update)
    /// asks "Update to X.Y.Z? (installed A.B.C)" and, on Yes only, installs it in a console window; No changes nothing. With
    /// nothing newer, no release, or no network, the MCP server reloads (T3LabRevit.Core.dll again, started if it was off) and
    /// the dialog says so, with the server's status (what the old Status button showed).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class UpdateCommand : IExternalCommand
    {
        const string Title = "T3Lab Revit MCP: Update";

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string python = Python.Find();
            Dictionary<string, string> info = T3Update.Check(python, Settings.DataDir, "Revit", out string why);
            if (T3Update.Get(info, "state") == "update")
            {
                Offer(info, python);
                return Result.Succeeded;
            }
            string head = info == null ? "Couldn't check for updates (" + why + ")." : T3Update.Get(info, "headline");
            try
            {
                CoreHost.Reload(data.Application);
                Settings.StartError = null;
                Say(head, "MCP server reloaded.\n\n" + CoreHost.Status());
            }
            catch (Exception ex)
            {
                Settings.StartError = CoreHost.Unwrap(ex).Message;
                Say(head, "The MCP server did not reload: " + Settings.StartError);
            }
            return Result.Succeeded;
        }

        static void Offer(Dictionary<string, string> info, string python)
        {
            string latest = T3Update.Get(info, "latest"), page = T3Update.Get(info, "page");
            bool installable = T3Update.Get(info, "installable") == "1" && T3Update.IsVersion(latest);
            var td = new TaskDialog(Title)
            {
                MainInstruction = T3Update.Get(info, "headline"),
                MainContent = T3Update.Get(info, "plan") + (installable ? "" : "\n\nOpen the release page?"),
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No,
            };
            if (td.Show() != TaskDialogResult.Yes) return;   // No: nothing changes
            try
            {
                if (installable)
                {
                    T3Update.Install(python, Settings.DataDir, "Revit", latest);
                    Say("Updating to " + latest, "The update runs in its own window and says Done when it has finished. " +
                        "Then restart Revit: Revit keeps the add-in it loaded until it closes.");
                }
                else if (T3Update.PageOk(page, "t3lab_mcp")) T3Update.OpenPage(page);
            }
            catch (Exception ex) { Say("Not updated", ex.Message); }
        }

        static void Say(string instruction, string content)
        {
            try { new TaskDialog(Title) { MainInstruction = instruction, MainContent = content }.Show(); }
            catch (Exception) { /* no UI yet */ }
        }
    }

    /// <summary>
    /// MCP Connection (ribbon; called Settings before): %APPDATA%\T3LabRevit\t3lab_mcp_settings.py in its own window (pythonw:
    /// no console behind it). Same window as T3Lab CAD MCP's MCP Connection button and the Agent Bar's; bridge.py settings on the command line.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string script = Path.Combine(Settings.DataDir, "t3lab_mcp_settings.py");
            if (!File.Exists(script))
            {
                CoreHost.Show("T3Lab MCP Connection", "The MCP Connection window is missing: " + script + "\nRun the one-line install from the README again.");
                return Result.Succeeded;
            }
            string python = Python.Find();
            if (python == null)
            {
                CoreHost.Show("T3Lab MCP Connection", "No Python 3 found. Run the one-line install from the README again: it sets one up.");
                return Result.Succeeded;
            }
            string windowed = Path.Combine(Path.GetDirectoryName(python) ?? "", "pythonw.exe");
            try
            {
                Process.Start(new ProcessStartInfo(File.Exists(windowed) ? windowed : python, $"-I \"{script}\" --host=Revit")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                });
            }
            catch (Exception ex) { CoreHost.Show("T3Lab MCP Connection", "Could not open MCP Connection: " + ex.Message); }
            return Result.Succeeded;
        }
    }

    /// <summary>The Python install.ps1 set up (embedded) or found: the same search as T3Lab CAD MCP's Connect.</summary>
    internal static class Python
    {
        internal static string Find()
        {
            var candidates = new List<string> { Path.Combine(Settings.DataDir, "python", "python.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "T3LabMCP", "python", "python.exe") };   // the common installer's
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string d = dir.Trim().Trim('"');
                // the WindowsApps python.exe is a stub that opens the Store unless Store Python is installed: tried last
                if (d.Length > 0 && d.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0) candidates.Add(Path.Combine(d, "python.exe"));
            }
            foreach (string root in new[]
                     {
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     })
            {
                try
                {
                    candidates.AddRange(Directory.GetDirectories(root, "Python3*").OrderByDescending(VersionOf).Select(d => Path.Combine(d, "python.exe")));
                }
                catch (Exception) { /* no such folder */ }
            }
            foreach (string exe in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
                if (File.Exists(exe) && Ask(exe, "-I -c \"import sys; print(sys.version_info[0])\"") == "3") return exe;
            string viaLauncher = Ask("py.exe", "-3 -c \"import sys; print(sys.executable)\"");
            return !string.IsNullOrEmpty(viaLauncher) && File.Exists(viaLauncher) ? viaLauncher : null;
        }

        /// <summary>"Python312" -> 312, so 3.12 sorts above 3.9.</summary>
        static int VersionOf(string dir)
        {
            string digits = new string(Path.GetFileName(dir).Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out int v) ? v : 0;
        }

        /// <summary>First line of a short command's output, or null (5 s at most: this runs on Revit's main thread).</summary>
        static string Ask(string exe, string args)
        {
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo(exe, args)
                       {
                           UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                       }))
                {
                    if (p == null) return null;
                    string line = p.StandardOutput.ReadLine();
                    if (!p.WaitForExit(5000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    return p.ExitCode == 0 ? line?.Trim() : null;
                }
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>The ribbon buttons need no document.</summary>
    public sealed class AlwaysAvailable : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication app, CategorySet selected) => true;
    }
}
