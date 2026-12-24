# T3Lab MCP

One home for the T3Lab MCP servers: they let an AI app (Claude, Codex, Cursor, VS Code, Gemini CLI and others) read and
change the model open in your BIM or CAD app.

| App | Folder | Server | How it reaches the app |
|---|---|---|---|
| Revit 2022–2027 | [`hosts/revit`](hosts/revit/README.md) | `t3lab-revit-mcp` | add-in |
| AutoCAD and Civil 3D 2022–2027 | [`hosts/autocad`](hosts/autocad/README.md) | `t3lab-cad-mcp` | add-in |
| SketchUp 2021–2026 | [`hosts/sketchup`](hosts/sketchup/README.md) | `t3lab-sketchup-mcp` | Ruby extension |
| Archicad 25+ | [`hosts/archicad`](hosts/archicad/README.md) | `t3lab-archicad-mcp` | Archicad's JSON API + Tapir |
| Tekla Structures 2023–2026 | [`hosts/tekla`](hosts/tekla/README.md) | `t3lab-tekla-mcp` | agent process (Tekla Open API) |

They were five repositories (`t3lab_mcp-revit`, `-cad`, `-sketchup`, `-archicad`, `-tekla`) until 1.2.4. Their history is in
this one: `git log hosts/revit` starts at the import, and the older commits are reachable from it (`git log --all`).

## Install

On Windows 10 or 11: Windows key → type `PowerShell` → Enter → paste this line → Enter:

```powershell
irm https://github.com/thanhtranarch/t3lab_mcp/releases/latest/download/install.ps1 | iex
```

It finds the BIM apps on this PC, installs their add-in and server, and adds the servers to every AI app it finds. **No T3Lab Harness,
no Revit, no .NET SDK and no admin rights needed.** Without Python 3.8+ it downloads the embeddable Python from python.org. Then restart
the BIM app and the AI app.

**Or let an AI app do it.** Paste this into Claude Code, Codex, Cursor or Gemini CLI on that PC:

> Install T3Lab MCP for me: https://github.com/thanhtranarch/t3lab_mcp — follow INSTALL_FOR_AI.md

| Afterwards | Command (PowerShell) |
|---|---|
| What is installed, which AI apps are connected | `& "$env:LOCALAPPDATA\T3LabMCP\t3lab-mcp.cmd" status` |
| The same, and does each BIM app answer | `… t3lab-mcp.cmd" doctor` |
| Connect the AI apps again (after installing a new one) | `… t3lab-mcp.cmd" connect` |
| Newest version | `… t3lab-mcp.cmd" update`, or the **Update** button in the BIM app |
| One app only | `… t3lab-mcp.cmd" install tekla` (`revit autocad sketchup archicad tekla`) |
| Remove | `… t3lab-mcp.cmd" remove`, or `remove tekla` |

**Without internet:** copy `install.ps1`, `t3lab-mcp.pyz` and the zips of the [latest release](https://github.com/thanhtranarch/t3lab_mcp/releases/latest)
into one folder, then in that folder: `powershell -ExecutionPolicy Bypass -File install.ps1 install --source .` (needs Python 3.8+).

### AI apps

| AI app | Connected by the installer |
|---|---|
| Claude Desktop (also the Microsoft Store build), Claude Code, Codex (ChatGPT), Cursor, VS Code (Copilot), GitHub Copilot CLI, Gemini CLI, Antigravity, Windsurf, Cline, OpenCode, Kiro, Amazon Q, LM Studio | yes; each config file is backed up first and other servers are kept |
| Any other app that runs local MCP servers | **MCP Connection › Copy config** in the BIM app |
| Claude and ChatGPT in the browser or on a phone | no: they cannot start a program on your PC |

Claude Desktop overwrites its config when it quits. If it is open, the server is added as soon as you quit it (tray icon › **Quit**).

## Layout

| Path | What |
|---|---|
| `hosts/<app>/` | what only that app has: add-in or extension, tools, bridge, tests, README |
| `shared/` | files that are the same for every app: MCP Connection, Agent Bar, Update, AI app registration, their tests |
| `installer/` | `install.ps1` and the `t3lab-mcp` program: install, connect, status, doctor, update, remove |
| `VERSION` | the one version of all five |
| `tools/dev.py` | build, test, package |

## Build and test

```bash
python tools/dev.py stage   [app ...]   # build/<app>/ = shared/ + hosts/<app>/, one complete tree
python tools/dev.py build   [app ...]   # the C# add-ins, every version of the app (needs the .NET 10 SDK)
python tools/dev.py test    [app ...]   # tests that need no BIM app (--no-dotnet without the C# ones; Tekla needs .NET 8 too)
python tools/dev.py package [app ...]   # the release zips, in dist/
python tools/dev.py installer           # t3lab-mcp.pyz and install.ps1 for those zips
python -I installer/test_installer.py   # the installer against a fake PC (Linux)
```

A push to `main` with a new version (`python tools/dev.py version X.Y.Z`) publishes one release with everything in it.

Edit `shared/` and `hosts/`, never `build/`. Paths and commands in an app's own README are relative to `build/<app>/`.

## License

[MIT License](LICENSE) · © T3Lab. It covers the T3Lab code in this repository.

The release zips also carry libraries of other owners, each under its own license: IronPython and .NET libraries (Revit), the Tekla Open API
of Trimble and its dependencies (Tekla).
