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

**Install:** releases still come from the five repositories; follow the Install section of the app's README above.

## Layout

| Path | What |
|---|---|
| `hosts/<app>/` | what only that app has: add-in or extension, tools, bridge, tests, README |
| `shared/` | files that are the same for every app: MCP Connection, Agent Bar, Update, AI app registration, their tests |
| `VERSION` | the one version of all five |
| `tools/dev.py` | build, test, package |

## Build and test

```bash
python tools/dev.py stage   [app ...]   # build/<app>/ = shared/ + hosts/<app>/, one complete tree
python tools/dev.py build   [app ...]   # the C# add-ins, every version of the app (needs the .NET 10 SDK)
python tools/dev.py test    [app ...]   # tests that need no BIM app (--no-dotnet without the C# ones; Tekla needs .NET 8 too)
python tools/dev.py package [app ...]   # the release zips, in dist/
```

Edit `shared/` and `hosts/`, never `build/`. Paths and commands in an app's own README are relative to `build/<app>/`.

## License

`hosts/revit` is under the [MIT License](hosts/revit/LICENSE). Everything else is © T3Lab, as in the repositories it came from.
