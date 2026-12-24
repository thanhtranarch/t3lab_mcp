using System.Windows;
using Autodesk.AutoCAD.Runtime;

[assembly: ExtensionApplication(typeof(T3LabCAD.Loader.LoaderApp))]
[assembly: CommandClass(typeof(T3LabCAD.Loader.Commands))]

namespace T3LabCAD.Loader
{
    /// <summary>Entry point AutoCAD calls when the bundle (or NETLOAD) loads this DLL.</summary>
    public sealed class LoaderApp : IExtensionApplication
    {
        public void Initialize()
        {
            if (Settings.AutoStart)
            {
                try { CoreHost.Start(); }
                catch (System.Exception ex) { CoreHost.Write("T3Lab CAD MCP: the server did not start: " + CoreHost.Unwrap(ex).Message); }
            }
            else CoreHost.Write("T3Lab CAD MCP is off (start with AutoCAD is off in MCP Connection). Update on the Add-ins tab, or T3MCPSTART, starts it.");

            try { T3Ribbon.Init(); }
            catch (System.Exception ex) { CoreHost.Write("T3Lab CAD MCP: ribbon panel not created: " + ex.Message); }
        }

        public void Terminate()
        {
            try { CoreHost.Stop(); }
            catch { /* AutoCAD is shutting down */ }
        }
    }

    /// <summary>
    /// The same flow as T3Lab Revit MCP's ribbon: Agent Cursors (starts the server when needed), MCP Connection, Update. The
    /// commands of the buttons the ribbon had before stay for typing: T3MCP / T3MCPSTART / T3MCPSTOP (a stopped server stays
    /// stopped at the next AutoCAD start), T3MCPCONNECT, T3MCPSTATUS, T3MCPRELOAD.
    /// </summary>
    public sealed class Commands
    {
        const string Stopped = "T3Lab CAD MCP: server stopped. AI apps can no longer reach this AutoCAD.\n" +
                               "It stays off at the next AutoCAD start until you press Start again.";

        /// <summary>Start / Stop (typed; the ribbon button is gone).</summary>
        [CommandMethod("T3LAB", "T3MCP", CommandFlags.Modal)]
        public void StartStop() => Guard(() =>
        {
            if (CoreHost.Running) Stop();
            else Start();
        });

        [CommandMethod("T3LAB", "T3MCPSTART", CommandFlags.Modal)]
        public void Start() => Guard(() =>
        {
            Settings.AutoStart = true;
            CoreHost.Start();
        });

        [CommandMethod("T3LAB", "T3MCPSTOP", CommandFlags.Modal)]
        public void Stop() => Guard(() =>
        {
            CoreHost.Stop();
            Settings.AutoStart = false;
            CoreHost.Write(Stopped);
        });

        /// <summary>Connect AI (typed; on the ribbon: MCP Connection > Connect all): the AI apps found on this PC get the t3lab-cad-mcp server.</summary>
        [CommandMethod("T3LAB", "T3MCPCONNECT", CommandFlags.Modal)]
        public void ConnectAi() => Guard(Connect.Run);

        /// <summary>MCP Connection (ribbon; called Settings before): the window of t3lab_mcp_settings.py, as T3Lab Revit MCP's MCP Connection button.
        /// The command keeps its name T3MCPSETTINGS (typed by users and scripts).</summary>
        [CommandMethod("T3LAB", "T3MCPSETTINGS", CommandFlags.Modal)]
        public void McpSettings() => Guard(() => CoreHost.Write(Connect.OpenSettings()));

        [CommandMethod("T3LAB", "T3MCPSTATUS", CommandFlags.Modal)]
        public void Status() => CoreHost.Write(CoreHost.Status());

        /// <summary>Loads T3LabCAD.Core.dll again from the bundle folder (after a rebuild + install); the ribbon's Update does it too.</summary>
        [CommandMethod("T3LAB", "T3MCPRELOAD", CommandFlags.Modal)]
        public void Reload() => Guard(CoreHost.Reload);

        /// <summary>Update (ribbon): a newer release asks first and installs after Yes; otherwise the MCP server reloads (UpdateFlow).</summary>
        [CommandMethod("T3LAB", "T3MCPUPDATE", CommandFlags.Modal)]
        public void Update() => Guard(UpdateFlow.Run);

        /// <summary>Agent Cursors on / off: the bar (and, if chosen, the pointers on the drawing) that show what AI apps do.</summary>
        [CommandMethod("T3LAB", "T3CURSORS", CommandFlags.Modal)]
        public void Cursors() => Guard(() =>
        {
            if (!CoreHost.Running) CoreHost.Start();   // as in Revit: the bar needs the server
            CoreHost.Write(CoreHost.ToggleAgentCursors());
        });

        static void Guard(System.Action action)
        {
            try { action(); }
            catch (System.Exception ex) { CoreHost.Write("T3Lab CAD MCP: " + CoreHost.Unwrap(ex).Message); }
        }
    }

    /// <summary>
    /// Update (T3MCPUPDATE, ribbon): t3lab_update.py through T3Update (same file as T3Lab Revit MCP's). A newer release on GitHub
    /// asks "Update to X.Y.Z? (installed A.B.C)" and, on Yes only, installs it in a console window; No changes nothing. With nothing
    /// newer, no release, or no network, the MCP server reloads (started if it was off) and the command line says so.
    /// </summary>
    internal static class UpdateFlow
    {
        const string Title = "T3Lab CAD MCP: Update";

        internal static void Run()
        {
            string python = Connect.FindPython();
            var info = T3Update.Check(python, Settings.DataDir, "AutoCAD", out string why);
            if (T3Update.Get(info, "state") == "update")
            {
                string latest = T3Update.Get(info, "latest"), page = T3Update.Get(info, "page");
                bool installable = T3Update.Get(info, "installable") == "1" && T3Update.IsVersion(latest);
                MessageBoxResult answer = MessageBox.Show(T3Update.Get(info, "headline") + "\n\n" + T3Update.Get(info, "plan") +
                    (installable ? "" : "\n\nOpen the release page?"), Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;   // No: nothing changes
                if (installable)
                {
                    T3Update.Install(python, Settings.DataDir, "AutoCAD", latest);
                    CoreHost.Write("T3Lab CAD MCP: the update to " + latest + " runs in its own window and says Done when it has finished. " +
                                   "Then restart AutoCAD: it keeps the loader it loaded until it closes.");
                }
                else if (T3Update.PageOk(page, "t3lab_mcp-cad")) T3Update.OpenPage(page);
                return;
            }
            string head = info == null ? "Couldn't check for updates (" + why + ")." : T3Update.Get(info, "headline");
            try
            {
                CoreHost.Reload();
                CoreHost.Write("T3Lab CAD MCP: " + head + " MCP server reloaded.");
            }
            catch (System.Exception ex) { CoreHost.Write("T3Lab CAD MCP: " + head + " The MCP server did not reload: " + CoreHost.Unwrap(ex).Message); }
        }
    }

    /// <summary>%APPDATA%\T3LabCAD\autostart.off keeps the server off at AutoCAD start (Start / Stop), as in T3Lab Revit MCP.</summary>
    internal static class Settings
    {
        internal static string DataDir => System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "T3LabCAD");
        static string OffFlag => System.IO.Path.Combine(DataDir, "autostart.off");

        internal static bool AutoStart
        {
            get => !System.IO.File.Exists(OffFlag);
            set
            {
                try
                {
                    if (value) { if (System.IO.File.Exists(OffFlag)) System.IO.File.Delete(OffFlag); }
                    else
                    {
                        System.IO.Directory.CreateDirectory(DataDir);
                        System.IO.File.WriteAllText(OffFlag, "T3Lab CAD MCP does not start with AutoCAD while this file exists.");
                    }
                }
                catch (System.Exception) { /* the flag is a convenience */ }
            }
        }
    }
}
