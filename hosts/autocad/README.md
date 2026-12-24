# T3Lab CAD MCP

An AutoCAD add-in (like T3Lab Revit MCP) that lets **Claude Desktop, Claude Code, Codex (ChatGPT), Cursor, VS Code Copilot,
Gemini CLI, Antigravity and Windsurf** work with **the drawing open in AutoCAD** over MCP. **Agent Cursors** show what each
AI app is doing, and **Pause** stops every change. One bundle for AutoCAD and Civil 3D 2022 → 2027 (and products based on AutoCAD):

| Series | AutoCAD / Civil 3D | .NET | Bundle folder |
|---|---|---|---|
| R24 | 2022–2024 (2021 also loads) | .NET Framework 4.8 | `Contents/R24` |
| R25 | 2025–2026 | .NET 8 | `Contents/R25` |
| R26 | 2027 | .NET 10 | `Contents/R26` |

The AutoCAD API comes from Autodesk's NuGet package `AutoCAD.NET`, so every series builds without AutoCAD installed.

```
AI app ──stdio MCP──> bridge.py (%APPDATA%\T3LabCAD) ──TCP 127.0.0.1:48900-48908──> T3LabCAD add-in in AutoCAD
```

| | |
|---|---|
| Supported | AutoCAD and Civil 3D 2022–2027 |
| MCP server | `t3lab-cad-mcp` |
| Ports | 48900–48908 |
| Data folder | `%APPDATA%\T3LabCAD` |
| Environment variables | `T3LABCAD_*` |
| Units | drawing units; entities by handle |
| Tools | 70 (68 in AutoCAD, 2 in the bridge) |

Part of the T3Lab MCP family. All five share one bridge design, MCP Connection, the T3Lab Agent Bar and version 1.3.0:

| App | Folder | How it reaches the app |
|---|---|---|
| Revit 2022–2027 | [`hosts/revit`](../revit/README.md) | add-in |
| AutoCAD and Civil 3D 2022–2027 | [`hosts/autocad`](../autocad/README.md) | add-in |
| SketchUp 2021–2026 | [`hosts/sketchup`](../sketchup/README.md) | Ruby extension |
| Archicad 25+ | [`hosts/archicad`](../archicad/README.md) | Archicad's JSON API + Tapir |
| Tekla Structures 2023–2026 | [`hosts/tekla`](../tekla/README.md) | agent process (Tekla Open API) |

## What AI apps can do

- **Read:** query entities (with length / area), text, attributes, layers, blocks, layouts, styles, xrefs; a screenshot for the AI app to look at.
- **Measure / take off:** distance, angle, area, intersections; totals of count / length / area per layer, type or block; block data to CSV for Excel.
- **Draw / edit:** 23 entity types (also tables, multileaders, attribute definitions, 8 dimension kinds, text with fields);
  change properties (also dynamic blocks, polyline vertices, table cells); move / copy / rotate / scale / mirror / align / array;
  offset / join / boundary / extend / trim / break / fillet / chamfer; edit inside a block definition (`space: "block:NAME"`);
  find and replace text; create blocks, sync attributes, explode.
- **Manage:** create / rename / delete layers, blocks, layouts, viewports, text styles, dimension styles, linetypes, views,
  groups, page setups, layer states, UCS, xrefs; purge; copy blocks / layers / styles from another file; data stored in the drawing; DWGPROPS.
- **References / Scan-to-BIM:** images, PDF, DWF, DGN as underlays; ReCap point clouds (.rcp / .rcs); Civil 3D: alignments,
  profiles, surfaces, pipe networks, COGO points, surface elevation, station / offset; create COGO points and add points to a TIN surface.
- **Files:** open, new, save (also as 2018…2000), save a copy, rename, delete drawings; browse folders; work in any open drawing, also one opened in the background.
- **Export:** PDF / DWFx / DWF per layout (`export_pdf`), several drawings into one PDF (`publish_pdf`), page setups, DXF, WBLOCK to a new .dwg (`export_entities`).
- **Commands:** `run_command` runs an AutoCAD command line when no tool covers the job.

## Install

Windows key → type `PowerShell` → Enter → paste this line → Enter:

```powershell
irm https://github.com/thanhtranarch/t3lab_mcp/releases/latest/download/install.ps1 | iex
```

It installs every T3Lab MCP this PC has the app for and adds them to every AI app it finds. No T3Lab Harness, no admin rights, nothing to
install first (without Python 3.8+ it downloads the embeddable Python). Only AutoCAD: see [the main README](../../README.md#install).

- The add-in goes to `%APPDATA%\Autodesk\ApplicationPlugins\T3LabCAD.bundle` (a trusted location AutoCAD loads at start), the bridge to
  `%APPDATA%\T3LabCAD\bridge.py`. No .NET SDK and no Revit needed.
- **Restart AutoCAD** after the first install, then type `T3MCPSTATUS` (or open **MCP Connection › Details**). The same lines as the status of T3Lab
  Revit MCP:

```
T3Lab CAD MCP v1.3.0: listening on 127.0.0.1:48900
68 tools · 0 calls · last: none
Queue: free
Agent Cursors: off
Log: %APPDATA%\T3LabCAD\logs\t3labcad.log
```

**From source** (developers; needs the .NET 10 SDK): `python tools/dev.py stage autocad` in the repository, then in `build/autocad`
`powershell -ExecutionPolicy Bypass -File scripts/install.ps1` (`-Series R26` builds one series only).

Check: `& "$env:LOCALAPPDATA\T3LabMCP\t3lab-mcp.cmd" doctor`, or `python -I "%APPDATA%\T3LabCAD\bridge.py" status` (exit 0 = AutoCAD answers).
T3Lab Harness and T3Lab MCP Control (in Revit) can install it too.

## Connect AI apps

The installer adds the server `t3lab-cad-mcp` to every AI app it finds on this PC: Claude Desktop, Claude Code, Codex (ChatGPT), Cursor, VS Code (Copilot), GitHub Copilot CLI, Gemini CLI, Antigravity, Windsurf, Cline, OpenCode, Kiro, Amazon Q and LM Studio. It backs up each config file first and leaves other servers alone. Restart each AI app afterwards (Claude Desktop: tray icon › **Quit**, then open it again).

To connect again, check or remove later:

- **MCP Connection › Connect** (see [MCP Connection](#mcp-connection))
- the command `T3MCPCONNECT` in AutoCAD (*Check* only checks)
- `python -I "%APPDATA%\T3LabCAD\bridge.py" connect [--check [--json]] [--remove] [--clients=a,b] [--dry-run] [--force]`

Any other MCP client: add this entry to its MCP config (**MCP Connection › Connect › Copy config** gives it with the real paths of this PC):

```json
{
  "mcpServers": {
    "t3lab-cad-mcp": {
      "command": "C:\\path\\to\\python.exe",
      "args": ["-I", "C:\\Users\\<you>\\AppData\\Roaming\\T3LabCAD\\bridge.py"]
    }
  }
}
```

## In AutoCAD

The add-in makes no tab of its own: its three buttons sit in the **T3Lab MCP** panel of AutoCAD's own **Add-ins** tab, in this
order. Same buttons, order, icons (ink + T3Lab orange, light / dark with `COLORTHEME`) and words as
[T3Lab Revit MCP](../revit/README.md) on Revit's Add-Ins tab. The MCP server starts with AutoCAD.

| Button | Command | What it does |
|---|---|---|
| **Agent Cursors** | `T3CURSORS` | Shows or hides the AI activity palette (starts the server if it is stopped) |
| **MCP Connection** | `T3MCPSETTINGS` | [MCP Connection](#mcp-connection): connect the AI apps with one button, their status; **Details**: the server's status and **Open log folder**; Settings tab: what AI apps may do, start with AutoCAD |
| **Update** | `T3MCPUPDATE` | A newer release on GitHub: asks *Update to X.Y.Z? (installed A.B.C)*, and only on **Yes** downloads it (SHA-256 checked) and installs it for your user in a console window; restart AutoCAD afterwards. Nothing newer, no release, or offline: reloads the MCP server (`T3LabCAD.Core.dll` again, started if it was off) and says *You have the latest version (A.B.C). MCP server reloaded.* / *Couldn't check for updates (offline). MCP server reloaded.* |

The buttons of 1.1.0 and before are typed commands now: **Start / Stop** `T3MCP` (`T3MCPSTART` / `T3MCPSTOP`; stopped stays
stopped at the next AutoCAD start until you start it, `%APPDATA%\T3LabCAD\autostart.off`), **Connect AI** `T3MCPCONNECT`
(also MCP Connection › **Connect all**), **Status** `T3MCPSTATUS` (also MCP Connection › **Details**), **Reload** `T3MCPRELOAD`
(also **Update**).

| Part | Role |
|---|---|
| `src/T3LabCAD.Loader` | The DLL AutoCAD loads (bundle autoloader): the commands and the ribbon panel. Loads Core from bytes, so Core can be replaced while AutoCAD runs. |
| `src/T3LabCAD.Core` | TCP server (localhost only); runs tools on AutoCAD's main thread, every change = one Undo step. |
| `bridge/t3lab_cad_bridge.py` | MCP stdio server (Python standard library only). Connects even while AutoCAD is closed, caches the tool list, handles several AutoCADs. |

## Review before apply (`dry_run` → `preview_token`)

14 write tools (`add_entities`, `update_entities`, `delete_entities`, `transform_entities`, `explode_entities`, `create_block`, `edit_geometry`, `replace_text`, `sync_block_attributes`, `set_layer`, `delete_layer`, `set_group`, `entity_data`, `purge`) take `dry_run=true`: the add-in runs the call for real in its own transaction, reads the entities it created, changed or erased, then **aborts** the transaction, so the drawing does not change. The answer has `changes` (each row: `id` = handle, `field`, `before`, `after`), `warnings`, `errors`, `can_apply` and a `preview_token`. Call the same tool again with the same arguments plus `preview_token` to apply exactly that change: once, within 15 minutes, as one Undo step, with `verify` (each row read again). If the drawing or the arguments changed since the preview, the call is refused with `stale_preview` (nothing ran). Other write tools given `dry_run` / `preview_token` answer `dry_run_unsupported`. The bridge sends these two arguments only to an add-in whose `health` lists `"dry_run"` in `capabilities`. Details: [docs/review-before-apply.md](docs/review-before-apply.md).

## MCP Connection

A small window, the same file in all five T3Lab MCPs (`bridge/t3lab_mcp_settings.py`): a short version of MCP Control in T3Lab Lite. Open it from the **MCP Connection** button (Add-ins › T3Lab MCP; called Settings before), the command `T3MCPSETTINGS`, the **MCP Connection** button of the T3Lab Agent Bar, or `python -I "%APPDATA%\T3LabCAD\bridge.py" settings`.

| Tab | What it does |
|---|---|
| **Connect** | One row per AI app found on this PC (Claude Desktop + Claude Code are one *Claude* row) with its state: *Connected* (read back from its file), *Update* (old bridge path, missing Python or no `-I`), *Connect*, *Retry* with the reason. *Connect all* · *Remove all* · *Check again* run `register_mcp.py` and read every file again; your own args, env and other servers are kept, each file is backed up first (newest 3 kept). *Details*: each app's config file(s), its state and what the last run wrote there. *Copy config* (*Show* to read it): the `mcpServers` JSON for other AI apps |
| **Settings** | What AI apps may do: *Read only* / *Change* / *Everything* (= `--tier` read · trusted · experimental) · blocked tools (`--deny`) · longest wait for a turn (`--queue-wait`) · audit log · start the MCP server with AutoCAD (`autostart.off`) |

Saved in `%APPDATA%\T3LabCAD\settings.json`. Every AI app that uses AutoCAD applies it from its next call: no restart. A `--tier` / `--deny` flag or a `T3LABCAD_*` variable in one AI app's config still wins for that app. No MCP tool can change these settings, only you: the window, or `bridge.py settings set tier=read deny=a,b queue_wait_s=60 audit=off`. The embeddable Python has no tkinter: there the window opens `settings.json` in Notepad instead.

**Theme** (Settings tab; the T3Lab Agent Bar uses it too): *Auto* follows AutoCAD's theme (`COLORTHEME`, followed when you change it), and Night while AutoCAD is closed; *Night* or *Paper* picks one (`bridge.py settings set theme=paper`). The colours are T3 Lattice, the design system of T3Lab Harness. On the cursors, orange marks an AI app from outside T3Lab and cyan marks T3Lab Harness; two agents at once never share a colour.

**Windows on ARM**: the add-in is x64, as AutoCAD is: Windows runs both under emulation. The bridge, MCP Connection and the Agent Bar run on the Python 3 you install, ARM64 included.

## Agent Cursors and the T3Lab Agent Bar

The same as Agent Cursors of T3Lab Revit MCP (layout, words, colours, buttons): which AI app works in AutoCAD, what it
plans and which step it is on. **Off** by default: the **Agent Cursors** button or `T3CURSORS`. When an AI app calls its
first tool while the palette is off, the command line suggests `T3CURSORS`.

- **The palette** (docks left / right, light / dark with `COLORTHEME`): per AI app (name from MCP `clientInfo`: Claude,
  Claude Code, Cursor, ChatGPT…) a coloured cursor, name, state, calls · changes, goal, plan *Step 2/5* with a progress bar
  and ✓ ▸ ○, a colour strip for the running action (read, create, edit, delete, file, view, command); then **RECENT** (the
  last 30 steps, scrolling; "–" = did not run because AutoCAD was busy) and **FILES**. States: *In line · 1 ahead* ·
  *Waiting for AutoCAD* (its turn, but AutoCAD shows a dialog) · *Working 12 s* · *Thinking ···* · *Idle · last step 3 min ago*.
- **One agent per chat:** two Claude Code windows are "Claude Code" and "Claude Code 2", two colours, two cursors.
- **Buttons** (same order as Revit): *Pause / Resume* (AI apps may only read and look; tools that change the drawing or
  write files are refused with a message for the AI app, waiting calls too) · *Select* (selects and zooms to what AI apps
  created or changed) · *Replay* (plays the steps again on the drawing) · *Clear*.
- **Show on drawing** (on by default, as in Revit): each AI app's cursor glides to where it works; green frame = create,
  blue = edit, red × = delete, grey = read (with entity and layer). Transient graphics only: not in the drawing, not in Undo, never plotted.
  - The cursor tag says **what was just done**: "Claude · Line 3450", "Circle Ø1000", "Block Door-900", "Line ×4".
  - **Draw-along:** for new lines, polylines, arcs and circles the cursor runs from start to end, with a coloured trail.
  - Two AI apps pointing at one place stand side by side.
- **Follow:** zooms to where the AI app just worked (as Follow in Revit).
- An AI app may call `t3lab_narrate` (goal, tasks, step, done) to show its plan; without it, the palette still shows each tool.
- Choices are saved in `%APPDATA%\T3LabCAD\agent_cursors.json`. X only closes the palette: `T3CURSORS` opens it again; typed
  while it is open, it turns Agent Cursors off. A display error is only logged, never breaks a tool call.

The multi-agent cursor idea comes from [swarm-cursors](https://github.com/thanhtranarch/swarm-cursors) (idea only, no code).

**T3Lab Agent Bar** (`python -I "%APPDATA%\T3LabCAD\bridge.py" bar`) is one window for all five T3Lab MCPs on this PC: every step and every file of every AI app, scrollable, filtered by app, with **MCP Connection** and Pause / Resume. It reads `%APPDATA%\T3Lab*\activity.jsonl` (tool names, file names and times; never argument values). Shared design: [`docs/agent-cursors-ui.md`](docs/agent-cursors-ui.md).

## Tools

| Group | Tools |
|---|---|
| State | `get_status`, `get_sysvars`, `set_sysvar`, `t3lab_narrate` (goal + steps for the Agent Cursors palette), `agent_cursors` (status · on · pause) |
| Drawings | `open_document` (a name without a folder = next to the open drawing), `new_document` (`save_as`), `activate_document`, `save_document` (dwg / dxf export, `copy=true` saves a copy, `version` 2018/2013/2010/2007/2004/2000), `close_document` |
| Files | `list_drawing_files` (browse a folder, marks open files), `rename_document` (an open drawing is closed → renamed → opened again), `delete_drawing_file` (to the Recycle Bin unless `permanent=true`) |
| Layouts | `list_layouts`, `activate_layout`, `create_layout` (new or a copy), `add_viewport` (model area + scale 1:100), `set_viewport` (scale, center, lock, on/off, freeze layers in the viewport) |
| Page setups / layer states | `set_page_setup` (plotter, paper, ctb, plot area, scale; assign to layouts, `*` = every layout), `layer_state` (list, save, restore, delete, rename, export / import .las) |
| Export / publish | `export_pdf` (layouts of the open drawing to PDF / DWFx / DWF: one multi-sheet file or one per layout; paper, ctb, area, scale; `list_options` lists plotters, papers, ctb), `publish_pdf` (layouts of several drawings, also closed ones, into one PDF by page setup). DXF: `save_document path=*.dxf`; PNG: `screenshot`; WBLOCK: `export_entities` |
| Layers | `list_layers`, `set_layer` (create / change / rename / on / freeze / lock / current), `delete_layer` (`merge_into`) |
| Styles / linetypes | `set_text_style` (TrueType or SHX font, height, width factor, oblique), `set_dim_style` (from a base style, any DIM* variable, updates dimensions), `load_linetype` (from acadiso.lin, wildcards) |
| Named objects | `list_named_objects`, `rename_object`, `delete_object`, `purge`: layers, blocks, layouts, text / dim styles, linetypes, views, UCS, groups, multileader / table styles, page setups (xrefs: list only); `import_from_drawing` (blocks / layers / styles / linetypes from another .dwg / .dwt, `replace=true` redefines) |
| Groups / views / xrefs | `set_group`, `save_view`, `restore_view`, `set_ucs` (get / world / set / save / restore; geolocation), `attach_xref` (attach / overlay, relative path), `manage_xref` (detach / reload / unload / bind / insert / repath) |
| Underlays / point clouds | `attach_underlay` (png / jpg / tif…, PDF page, DWF / DWFx sheet, DGN model), `attach_point_cloud` (ReCap .rcp / .rcs for Scan-to-BIM) |
| Civil 3D (only in Civil 3D) | `civil_query` (summary, alignment, profile, surface, pipe_network, cogo_point; `elevation_at`, `station_offset`), `civil_points` (COGO points, points into a TIN surface, creates the surface if missing) |
| Read | `query_entities` (filter by type, layer, block, text, colour, linetype, closed, window, handle; `totals` adds length / area; `detail=full`; pages), `get_texts` (TEXT / MTEXT / ATTRIB / MLEADER), `list_blocks`, `selection` |
| Drawing data | `entity_data` (key / value data stored in the drawing), `drawing_properties` (as DWGPROPS) |
| Measure / take off | `measure` (distance, angle, area, length, bbox, closest, intersections), `quantity_takeoff` (count / length / area per layer, type, block; unit factor; CSV), `extract_block_data` (one row per insert: position, attributes, dynamic properties; CSV) |
| Draw / edit | `add_entities` (line, polyline, rectangle, circle, arc, ellipse, point, text, mtext, attdef, insert + attributes, hatch, spline, table, mleader, dim_aligned, dim_linear, dim_radius, dim_diameter, dim_angular, dim_arc, dim_ordinate, dim_chain; text / mtext with a `field`), `update_entities` (also `dynamic_props`, polyline `points`, table `cells`, `draw_order`), `delete_entities`, `transform_entities` (move / copy / rotate / scale / mirror / align, `array_rect`, `array_polar`), `create_block`, `explode_entities` |
| Bulk edits | `replace_text` (TEXT, MTEXT, attributes, dims, mleaders, table cells; regex; `dry_run`), `edit_geometry` (offset, join, boundary, extend, trim, break, fillet, chamfer), `sync_block_attributes` (as ATTSYNC), `update_fields` (as UPDATEFIELD) |
| Inside a block | `add_entities` / `query_entities` / `get_texts` with `space: "block:NAME"`, then `update_entities` / `delete_entities` by handle: edits the block definition without BEDIT (every insert follows) |
| View | `zoom`, `screenshot` (PNG for the AI app to look at) |
| Commands | `run_command` (sends an AutoCAD command line, waits for it, reports new entities, presses Esc if it hangs), `cancel_command`, `reload_addin` |
| Bridge | `list_autocad_instances`, `switch_autocad_instance` |

**Create / rename / delete by object kind**

| Kind | Create | Rename | Delete |
|---|---|---|---|
| Drawing file | `new_document save_as`, `save_document` | `rename_document` | `delete_drawing_file` |
| Layer | `set_layer`, `import_from_drawing` | `set_layer new_name` / `rename_object` | `delete_layer` / `delete_object` / `purge` |
| Block | `create_block` (attributes: `add_entities type=attdef` first), `add_entities insert block_file`, `import_from_drawing` | `rename_object` | `delete_object` (`erase_references`) / `purge` |
| Layout | `create_layout` | `rename_object` | `delete_object` |
| Text / dim style | `set_text_style`, `set_dim_style`, `import_from_drawing` | `new_name` / `rename_object` | `delete_object` / `purge` |
| Linetype | `load_linetype`, `import_from_drawing` | `rename_object` | `delete_object` / `purge` |
| View | `save_view` | `rename_object` | `delete_object` |
| UCS | `set_ucs save` | `rename_object` | `delete_object` |
| Page setup | `set_page_setup` | `rename_object` | `delete_object` |
| Layer state | `layer_state save` / `import` | `layer_state rename` | `layer_state delete` |
| Group | `set_group` | `rename_object` | `delete_object` (ungroup) |
| Xref | `attach_xref` | — (an xref is not renamed: its layers / styles keep their names) | `manage_xref detach` |
| Entity | `add_entities` | — | `delete_entities` |

**Export**

| Format | Tool |
|---|---|
| PDF / DWFx / DWF per layout of the open drawing | `export_pdf` (one multi-sheet file, or `separate_files=true`) |
| One PDF from several drawings (also closed ones) | `publish_pdf` |
| DXF | `save_document path=...dxf version=2018` |
| Older DWG / a copy | `save_document version=2013`, `copy=true` |
| PNG of the current view | `screenshot save_path=...png` |
| New DWG from entities / a block (WBLOCK) | `export_entities` |
| Layer state .las | `layer_state action=export` |
| CSV for Excel (UTF-8, keeps Vietnamese text) | `quantity_takeoff csv_path=...`, `extract_block_data csv_path=...` (`delimiter=";"` when Excel uses a decimal comma) |

### Example requests

| You say | The AI app uses |
|---|---|
| "Open A-101.dwg in the project folder" | `list_drawing_files` → `open_document` |
| "Export every layout to one A3 PDF, black and white" | `export_pdf layouts=["*"] paper=A3 plot_style=monochrome.ctb` |
| "Combine the layouts of these 3 drawings into one PDF" | `publish_pdf drawings=[...]` |
| "Rename layer A-WALL to A-TUONG, delete unused layers" | `rename_object kind=layer` → `purge kinds=["layer"]` |
| "Create an Arial 2.5 text style and a 1:100 dim style" | `set_text_style` → `set_dim_style props={DIMSCALE: 100, ...}` |
| "Create layout A1-01 with a viewport on the living room at 1:50" | `create_layout` → `add_viewport scale=1:50 view_window=...` |
| "List the door blocks and how many there are" | `list_blocks name=DOOR*` or `query_entities types=["INSERT"] block_names=["DOOR*"]` |
| "Save a 2013 copy for the client" | `save_document copy=true version=2013 path=...` |
| "Attach the architectural background as an xref" | `attach_xref relative_path=true` |
| "Total hatch area on layer A-SAN, in m²" | `quantity_takeoff layers=["A-SAN"] types=["HATCH"] area_factor=0.000001` |
| "Export the door list and attributes to Excel" | `extract_block_data block_names=["DOOR*"] csv_path=...` |
| "Change every 'P.KHÁCH' to 'PHÒNG KHÁCH'" | `replace_text dry_run=true` (preview, returns a `preview_token`) → `replace_text preview_token=…` |
| "Offset this outline 200 outwards" | `edit_geometry operation=offset distance=200 side_point=...` |
| "Take the new title block from the template, update every sheet" | `import_from_drawing kind=block replace=true` → `sync_block_attributes` |
| "Lock the viewport, freeze the interior layers in it" | `set_viewport locked=true freeze_layers=["I-*"]` |
| "Distance between two grids, area of this room" | `measure mode=distance` / `measure mode=area handles=[...]` |
| "Fillet these two walls R500, trim the end of this line" | `edit_geometry operation=fillet radius=500` / `operation=trim` |
| "Lay out 5 × 8 columns, 6000 apart" | `transform_entities operation=array_rect rows=5 columns=8 ...` |
| "Write the room area so it updates itself" | `add_entities type=text field={type: area, handle: ..., factor: 0.000001}` → `update_fields` |
| "Edit the title block inside block TITLE, add a logo" | `add_entities space="block:TITLE"` |
| "Save the current layer state, turn the interior layers off" | `layer_state action=save` → `set_layer` |
| "An A1 1:100 page setup for every layout" | `set_page_setup paper=A1 scale=1:100 apply_to=["*"]` |
| "Insert the .rcp scan, set the UCS along the wall" | `attach_point_cloud` → `set_ucs action=set` |
| "Elevation of surface EG at these points" (Civil 3D) | `civil_query elevation_at={surface: EG, points: [...]}` |

## Several drawings at once · working in the background

- **No switching:** a tool with an `autocad_document` argument (marked `*` by `B tools`) works in any open drawing: the
  active one, another open one, or one opened **in the background**, without changing what you are looking at. The result
  names the `document` with `active_document: false`; the Agent Cursors palette shows "· in <file>".
- **Open in the background:** `open_document path=... background=true` (reads the .dwg into memory): no window, you do not
  see it, the active drawing stays. Save / close: `save_document document=<name> [path=...]`,
  `close_document document=<name> save=true|discard_changes=true`.
- **Tools that need the active drawing** (no `autocad_document`: zoom, views, screenshot, selection, UCS, system variables,
  layouts / viewports / page setups, PDF plotting, `run_command`; `edit_geometry operation=boundary`) called with another
  drawing's `autocad_document` are refused before they run: `{"error_code": "needs_active_document", "nothing_ran": true}`.
- Which tool works where is proven from the source: `python -I scripts/check_tool_scopes.py` (CI); a tool declares
  `scope: ToolScope.Active` or `ToolScope.Open` (needs a drawing open in AutoCAD, not one in the background) in `Registry.Add`.
- Limit: AutoCAD runs one API call at a time, so several drawings are worked on **in turns** (fair queue). For real parallel
  work, open several AutoCADs (one port each, `B status` lists them) and pin one with `--port`.
- A drawing in the background is a `.dwg` only; saving overwrites that file (changes someone else made meanwhile are lost).
  Each call sets `WorkingDatabase` to the target drawing and back. Stopping the server (Stop / Reload / quitting AutoCAD)
  drops unsaved background drawings (logged).

## Commands: ribbon and typed commands, command line, MCP tools

Everything you can do in AutoCAD also works from a shell (`B` = `python -I "%APPDATA%\T3LabCAD\bridge.py"`) and, except what only you may do, from an AI app over MCP.

| Action | AutoCAD (Add-ins › T3Lab MCP · typed command) | Command line | MCP tool |
|---|---|---|---|
| Start / stop the server | (starts with AutoCAD) · Update · `T3MCP` (`T3MCPSTART`, `T3MCPSTOP`) | — (`B status` says whether it runs) | — |
| Agent Cursors | Agent Cursors · `T3CURSORS` | `B cursors status\|on\|pause` | `agent_cursors` (status · on · pause) |
| Turn Agent Cursors off · Resume | buttons on the palette / `T3CURSORS` | — (you only) | — (you only) |
| Connect AI apps | MCP Connection › Connect all · `T3MCPCONNECT` | `B connect [--check [--json]] [--remove]` | — |
| MCP Connection | MCP Connection · `T3MCPSETTINGS` | `B settings` (window) · `B settings show` · `B settings set tier=read ...` | — (you only) |
| Status | MCP Connection › Details · `T3MCPSTATUS` | `B status` | `get_status` |
| Reload the core | Update (when nothing is newer) · `T3MCPRELOAD` | `B reload` | `reload_addin` |
| Update to the latest version | Update · `T3MCPUPDATE` | `B update` (asks) · `B update --check` | — (you only) |
| Any tool | — | `B call <tool> --param=value` | the tool itself |
| Check exported files | — | `B verify <file\|folder> --expect=N` | — |

Turning Agent Cursors off and Resume are yours only: an AI app may not hide its work or lift your Pause.

## Command line (CLI)

```
B help                                                    # every command
B tools layer                                             # tools matching a word, * = works in any open document
B help update_entities                                    # parameters: type, required, choices
B call query_entities --out=tsv --pick=handle,type,layer  # one row per item, readable in Excel / awk
B verify "D:\Export" --ext=pdf,dwg --expect=12            # exported files exist, are not empty, have the right format

```

Same path as MCP: tier, audit, queue; Agent Cursors shows "cli". `--port=<n>` picks one AutoCAD (`B status` lists them); `--document=<name>` works in another open document without switching. Exit codes: 0 done · 1 the tool or AutoCAD refused or failed (`error_code`) · 2 wrong command or arguments (nothing ran).

## Several AI apps at once · bridge options

AutoCAD runs one call at a time. The add-in queues calls fairly (`Conductor.cs`, the same file as T3Lab Revit MCP): a person
chatting goes before autonomous agents, then round robin per agent, so one busy agent does not block the others.
`cancel_command` and `t3lab_narrate` never wait in line. `T3MCPSTATUS` and `health` show who holds AutoCAD and how many calls wait. A call that cannot start within `queue_wait_s` (default 45 s) does **not** run and returns `{"error_code": "autocad_busy", "nothing_ran": true, "retry_after_s": …, "running": {…}}`, so nothing changes after the AI app has given up.

Add these to the `args` of `t3lab-cad-mcp` in an AI app's config, or set the variables (own `T3LABCAD_` prefix: the `T3LAB_*` variables of T3Lab pyRevit do not affect it):

| Option | Variable | What it does |
|---|---|---|
| `--tier=read` · `trusted` · `experimental` | `T3LABCAD_TIER` | `read`: read tools only · `trusted` (default): also tools that change the model or write files · `experimental`: also `run_command`. A tool above the tier is hidden and refused (`tier_denied`) before it reaches AutoCAD |
| `--deny=a,b` | `T3LABCAD_DENY` | Turn some tools off for this AI app (`tool_denied`) |
| `--agent=<name>` | `T3LABCAD_AGENT` | Name shown on Agent Cursors and the Agent Bar (default: the AI app's name) |
| `--lane=person` · `task` · `auto` | `T3LABCAD_LANE` | Queue order (autonomous bots: `auto`). Order only, no rights |
| `--queue-wait=45` | `T3LABCAD_QUEUE_WAIT_S` | Longest wait for a turn, in seconds |
| `--audit=0` | `T3LABCAD_AUDIT=0` | Turn off the log `%APPDATA%\T3LabCAD\audit\<date>.jsonl` (one line per call: agent, tool, ok / error_code, time; never arguments) |

Errors an AI app acts on are JSON `{error_code, message, retryable, nothing_ran, hint}`: `autocad_busy`, `paused_by_user`, `needs_active_document` (add-in); `tier_denied`, `tool_denied`, `autocad_not_running`, `timeout`, `bridge_error` (bridge).

## Running beside other T3Lab tools

Every T3Lab MCP can run on the same PC, and T3Lab (pyRevit) too. Nothing is shared but the T3Lab Agent Bar, which reads every `activity.jsonl`; Connect only writes or removes its own server entry.

| | MCP server | Ports | Data folder | Environment variables |
|---|---|---|---|---|
| T3Lab Revit MCP | `t3lab-revit-mcp` | 48910–48918 | `%APPDATA%\T3LabRevit` | `T3LABREVIT_*` |
| T3Lab CAD MCP | `t3lab-cad-mcp` | 48900–48908 | `%APPDATA%\T3LabCAD` | `T3LABCAD_*` |
| T3Lab SketchUp MCP | `t3lab-sketchup-mcp` | 48920–48928 | `%APPDATA%\T3LabSketchUp` | `T3LABSKETCHUP_*` |
| T3Lab Archicad MCP | `t3lab-archicad-mcp` | Archicad's JSON API, 19723–19743 | `%APPDATA%\T3LabArchicad` | `T3LABARCHICAD_*` |
| T3Lab Tekla MCP | `t3lab-tekla-mcp` | 48930–48938 | `%APPDATA%\T3LabTekla` | `T3LABTEKLA_*` |
| T3Lab (pyRevit, t3lab-revit-api) | `t3lab-revit` | 48884–48894 | `%APPDATA%\T3LabAI` | `T3LAB_*` |

**With T3Lab (pyRevit, t3lab-revit-api):** its MCP Control › Connect installs **this same package** (`T3LabCAD.zip` of the
latest release) and writes the same entry `t3lab-cad-mcp` = `python -I %APPDATA%\T3LabCAD\bridge.py` as Connect all here, so
whichever writes last is right. The old name `t3lab-autocad` is replaced by both sides on the next Connect, only when that
entry runs this bridge. This holds because of:

| Contract | Where |
|---|---|
| The zip holds only `T3LabCAD.bundle/`, `T3LabCAD/`, `manifest.json` (T3Lab's installer refuses other files) | `scripts/package.py` stops the build on a stray file |
| `bridge.py` without arguments = MCP stdio | the bridge's `main()` |
| Old Loader + new Core (Connect updates while AutoCAD is open and the Loader is locked): `Entry.Start(string, Action)`, `Stop`, `Status`, `ToggleAgentCursors` keep their signatures | `src/T3LabCAD.Core/Entry.cs` |
| Ports 48900–48908 and `T3LABCAD_*` variables, apart from T3Lab's | the bridge, `src/T3LabCAD.Core/Entry.cs` |

## Safety

- The add-in listens on `127.0.0.1` only and, from this version, needs a token (wire protocol 1): at start the add-in writes a random token to `%APPDATA%\T3LabCAD\auth_token`, and every request must carry `"auth"`. Without it `health` gives only a short answer (`authorized: false`) and every other method is refused (`-32001`, `unauthorized`). The bridge and T3Lab Harness read this file themselves.
- Every change is one Undo step in AutoCAD.
- **Pause** refuses every tool that changes the model or writes files; read tools still run. Only you resume.
- The tier decides what an AI app may do (MCP Connection); `run_command` needs `experimental`.

- `run_command` refuses AutoLISP (`(`, `!`) and commands that load or run code or start other programs (SHELL, NETLOAD, APPLOAD, SCRIPT, VBARUN…).
- Write tools are refused while you are in the middle of a command.
- `close_document` does not close an unsaved drawing unless `save=true` or `discard_changes=true`; `rename_document` the same (`save_changes=true`).
- `delete_drawing_file` deletes only AutoCAD files (.dwg, .dxf, .dwt, .dws, .bak, .sv$) that are not open, to the Recycle Bin by default; network and USB drives need `permanent=true`.
- `delete_object` / `purge` never delete objects in use, layer 0, the Standard style, current objects, Model or the last paper layout; `purge dry_run=true` only reports. Several names at once: each succeeds or fails on its own.
- Layers and styles of an xref (`XREF|NAME`) are not renamed or deleted; use `manage_xref` for xrefs.
- `export_entities` does not overwrite an existing file unless `overwrite=true`, and never writes into an open drawing.
- `space: "block:NAME"` does not edit xrefs, layouts or anonymous blocks (dynamic blocks / dims); editing a block changes every insert of it.
- Arrays: at most 5 000 copies per call.
- `replace_text` skips entities on locked layers (counted); formatted MTEXT that splits the searched text is reported, not changed. `dry_run=true` previews (then `preview_token` applies exactly that preview).
- `sync_block_attributes` keeps attribute values; position / text style follow the block definition unless `keep_positions=true`. Attributes no longer in the definition are removed (`remove_extra=false` keeps them).
- `import_from_drawing replace=true` redefines existing blocks / layers / styles (marked destructive); every insert of a block changes with it.
- `quantity_takeoff` / `extract_block_data` overwrite an old CSV (an error if Excel has it open).
- `export_pdf` / `publish_pdf` overwrite an old PDF (an error if a PDF viewer has it open), set `BACKGROUNDPLOT=0` for the plot and put it back, and return to the layout you were on.
- Text, layer, block and attribute names are data typed by the person who drew them: AI apps are told to treat them as data, not instructions.

## Build and test

Tool sources (`src/T3LabCAD.Core/Tools/`):

| File | Tools |
|---|---|
| `StatusTools.cs` | state, system variables |
| `DocumentTools.cs` | open / new / save / close / switch drawings, list / activate layouts |
| `FileTools.cs` | find / rename / delete drawing files |
| `LayoutTools.cs` | create layouts, add / change viewports |
| `ExportTools.cs` | `export_pdf` (PlotEngine), `publish_pdf` (Publisher + DSD) |
| `LayerTools.cs` | layers |
| `StyleTools.cs` | text styles, dim styles, linetypes |
| `NamedObjectTools.cs` | list / rename / delete / purge named objects, groups |
| `ImportTools.cs` | `import_from_drawing` |
| `QueryTools.cs` | entity, text, block and selection queries |
| `MeasureTools.cs` | `measure`, `quantity_takeoff`, `extract_block_data` |
| `EditTools.cs` | draw, edit, delete, transform, blocks, explode |
| `Annotation.cs` | `add_entities` kinds: table, mleader, dim radius / diameter / angular / arc / ordinate / chain |
| `ModifyTools.cs` | `replace_text`, `edit_geometry`, `sync_block_attributes` |
| `GeometryOps.cs` | extend, trim, break, fillet, chamfer (for `edit_geometry`) |
| `FieldTools.cs` | fields in text / mtext, `update_fields` |
| `SheetTools.cs` | `set_page_setup`, `layer_state` |
| `ReferenceTools.cs` | `attach_underlay`, `export_entities` (WBLOCK), `set_ucs` |
| `CivilTools.cs` | `attach_point_cloud`, `civil_query`, `civil_points` (Civil 3D through reflection: no Civil 3D DLL reference, plain AutoCAD still loads) |
| `XrefTools.cs` | xrefs |
| `ViewTools.cs` | zoom, screenshot, named views |
| `CommandTools.cs` | `run_command`, `cancel_command`, `reload_addin` |

Agent Cursors (`src/T3LabCAD.Core/`): `AgentCursors.cs` (steps, AI app names, `t3lab_narrate`, settings), `ActivityPalette.cs`
(the palette), `CursorOverlay.cs` (cursors and frames on the drawing with TransientManager); hooked in `Rpc.CallTool`.
The queue (`src/T3LabCAD.Core/Conductor.cs`): one AutoCAD slot for every AI app, no AutoCAD API, its own test without AutoCAD.
Review before apply: `Preview.cs` (dry run / apply / verify, the part that uses the AutoCAD API), `PreviewTokens.cs` (argument hash, change counter, tokens; the same code as T3Lab Revit MCP) and `Auth.cs` (the wire protocol 1 token). The part without the AutoCAD API is tested with `dotnet run --project tests/preview_test`. A new tool that should have a preview: `preview: true` in `Registry.Add` (only a `Write` tool that runs in one transaction, the default `tx`).

Shared helpers: `Acad.cs` (space, layer, colour…), `Describe.cs` (entity → JSON), `Metrics.cs` (length / area), `Csv.cs` (UTF-8 CSV for Excel).

Adding a tool: a method in one of the files above and `Registry.Add(...)` in `Register()` (schema with the `Sch` helper); a new
file adds `XxxTools.Register()` to `Registry.Build()`. Pick a `ToolKind`:

- `Read`: read only, with a transaction ready (`ctx.Tr`).
- `Write`: locks the document; the transaction commits on return and rolls back on an error = one Undo step. `tx: false` when the tool opens its own transactions (layout switch, plot, xref reload…).
- `App`: opens / closes / switches drawings in AutoCAD's application context (`ExecuteInApplicationContext`). Code in the document context that switches the active drawing hangs until the old drawing is active again.
- `background: true`: runs on the socket thread and calls `Entry.Main.Run` when it needs AutoCAD (`run_command`, `list_drawing_files`).
- `writesFiles: true`: a `Read` tool that may write files (CSV): not declared read-only to AI apps.
- `preview: true`: a `Write` tool with `dry_run` / `preview_token` (review before apply); only when every change is inside the call's transaction (no commands sent, no files written, no system variables changed).

`bridge/tools_snapshot.json` is the tool list sent while AutoCAD is closed. After adding or changing a tool, build it again
from the source (no AutoCAD needed; CI checks it with `--check`). The script reads the `Registry.Add` calls, so a tool
description must be string literals joined with `+`, a `const string` or a `static readonly string[]`, not `$"..."`:

```bash
python -I scripts/gen_tools_snapshot.py
```

Update while AutoCAD is open: run `scripts/install.ps1` again, then type `T3MCPRELOAD` (or call `reload_addin`).
`T3LabCAD.Loader.dll` is locked by AutoCAD: a Loader change needs an AutoCAD restart. In a release zip the loader is named after its build (`T3LabCAD.Loader.<build>.dll`) and `PackageContents.xml` names it, so the Update button copies the new loader next to the locked one: press Update, then reopen AutoCAD.

Tests:

```bash
python -I tests/smoke_bridge.py
python -I tests/test_register.py
python -I tests/test_settings.py
python -I scripts/gen_tools_snapshot.py --check
python -I scripts/check_tool_scopes.py
dotnet run --project tests/conductor_test
dotnet run --project tests/preview_test
python -I tests/smoke_live.py          # needs a running AutoCAD (Windows)
```

- `smoke_bridge.py` runs without AutoCAD (`tests/mock_autocad.py`) and checks that the offline tool list matches the snapshot.
- `smoke_live.py` needs AutoCAD. It only **reads** the drawing you have open; every write happens in a new drawing, and
  file work in `%TEMP%\t3labcad_live_<pid>`, deleted at the end. It covers layouts, styles, linetypes, blocks, groups,
  views, explode, purge, measure, join, boundary, intersections, tables, mleaders, dims, `replace_text`, attributes,
  viewports, one call = one Undo step, extend / trim / break / fillet / chamfer, arrays, `block:NAME` edits, fields,
  `t3lab_narrate`, layer states, page setups, UCS, WBLOCK, underlays, export / publish PDF and `reload_addin`.

Release: `.github/workflows/release.yml` builds the three series on Ubuntu, runs `python scripts/package.py` and uploads
`T3LabCAD.zip` to the GitHub release `v<Version>` (`src/Directory.Build.props`) on every merge to `main`, on a `v*` tag, or with
**Run workflow**. A push leaves a version that is already published as it is (only **Run workflow** replaces its zip); a new release needs a new `<Version>` (`src/Directory.Build.props`,
`AppVersion` in `bundle/PackageContents.xml` and `Entry.Version`). MCP Control in T3Lab downloads
`releases/latest/download/T3LabCAD.zip`.

## Troubleshooting

| Symptom | What to do |
|---|---|
| The AI app says AutoCAD is not reachable | Open AutoCAD; `T3MCPSTATUS` must say *listening on 127.0.0.1:489xx*. No T3Lab MCP panel → `NETLOAD` `T3LabCAD.Loader.dll` from the bundle folder, or install again |
| The AI app does not list the server | Quit the AI app fully and open it again (Claude Desktop: tray icon › Quit). `bridge.py connect --check` shows which apps are connected |
| `autocad_busy` | Another AI app is using AutoCAD (see `running`), or AutoCAD shows a dialog. Nothing ran; the AI app tries again after `retry_after_s` |
| `paused_by_user` | You paused AI changes: **Resume** on the Agent Cursors palette |
| `tier_denied` / `tool_denied` | The tool is above the tier or blocked: **MCP Connection › Settings**, or the flags in that AI app's config |
| Logs | `%APPDATA%\T3LabCAD\logs\t3labcad.log` |

## Status

Builds for the three series; the bridge, registration and settings tests run without AutoCAD; `smoke_live.py` runs against a
real AutoCAD on Windows. **NEEDS VERIFICATION in AutoCAD** for anything changed since the last live run.

Planned (not done yet), in order:

1. Convert TCVN3 / VNI text to Unicode (`convert_text_encoding`; `get_texts` decodes it).
2. `audit_drawing` / `clean_drawing` (AUDIT, deep purge, empty / duplicate entities).
3. `layer_standard`: check / apply a layer standard from CSV.
4. `tag_areas` (room areas), hatch by picked point, hatch edits.
5. `table_data`: CSV ↔ table.
6. `title_blocks`: fill in / read title blocks in bulk; `create_layout` from a template file.
7. Point clouds: crop / slice; `rectify_geometry` (straighten, square up).
8. Filter `query_entities` by data stored with `entity_data`.
9. `coordinate_transform` (matrix, Helmert), `survey_points`.
10. `draw_grid` (grid lines), dim_chain along a polyline, `text_tools`.
11. `inspect_drawing_file` (read a closed file), publish a whole folder, `export_pdf` to PNG.
12. `compare_drawings`, revision clouds.
13. `solid_ops` (3D solids), volumes, 3D views.

## Version history

| Version | Changes |
|---|---|
| 1.2.0 | Settings renamed **MCP Connection**: one Connect press per AI app, with the app's logo and the result of writing its config; rounded window. Ribbon/toolbar: **Agent Cursors**, **MCP Connection**, **Update** (Start / Stop removed: the server starts with the app). **Update** checks GitHub for a newer release and installs it for this user (otherwise reloads the MCP server). Agent Cursors: new cursor look, smoother gestures, labels when zoomed out. |
| 1.2.1 | Agent Cursors bar keeps its buttons when made smaller; titles shown once (caption only); a theme picked in MCP Connection applies and saves at once, and the in-app bars follow it; new T3Lab caption icon; MCP Connection is one layer (cards only). |
| 1.2.2 | The full "Agent Cursors" heading is back beside the T3Lab wordmark in the Agent Bar (Archicad, Tekla) and the SketchUp bar (the AutoCAD palette keeps it in the caption only); the Revit Agent Cursors card has a 1 px edge and a soft shadow again. |
| 1.2.3 | Rounded buttons are drawn smooth (no jagged corners) in MCP Connection and the Agent Bar; new ribbon / toolbar icons in ink + T3Lab orange (Agent Cursors, MCP Connection, Update), light and night sets. |
| 1.2.4 | **Update** works without closing the app: press Update, then reopen the app (AutoCAD: the loader is named after its build, so the new one is copied next to the locked one; Revit: the locked loader is renamed aside). Update remembers the installed build, so a release rebuilt under the same version is offered again. Agent Bar buttons and heading show their icons. |
| 1.3.0 | One repository for all five MCPs, [t3lab_mcp](https://github.com/thanhtranarch/t3lab_mcp); **Update** reads its releases. One installer for every app, without T3Lab Harness, Revit or an SDK: one PowerShell line, then `status`, `doctor`, `connect`, `update`, `remove`. Connect also knows Cline, OpenCode, Kiro, Amazon Q and LM Studio (14 AI apps). |
| 1.1.0 | Default tier `trusted`: `run_command` now needs tier `experimental` (a tier already saved in MCP Connection is kept). Wire protocol 1 (auth token) and review before apply (`dry_run` / `preview_token`). Release workflow: a push to `main` no longer replaces the files of a version that is already published (run the workflow by hand for that). |
| 1.0.0 | First release, version 1.0.0 for every T3Lab MCP (Revit, CAD, SketchUp, Archicad, Tekla); earlier history folded in. AutoCAD / Civil 3D 2022–2027 add-in (**T3Lab MCP** panel on the Add-ins tab), server `t3lab-cad-mcp`, several drawings at once (also opened in the background), fair queue (`autocad_busy`), Agent Cursors (RECENT 30 steps + FILES, scrolling), stdio bridge + CLI, `activity.jsonl` + T3Lab Agent Bar, MCP Settings. |

## License

[MIT License](../../LICENSE) · © T3Lab
