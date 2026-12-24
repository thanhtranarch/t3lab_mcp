# Review before apply (`dry_run` → `preview_token`) and wire protocol 1

A client (an AI app, or T3Lab Harness) can see exactly what a write would change, show it to the person, and then apply
exactly that, or nothing. Same contract as T3Lab Revit MCP (its `docs/review-before-apply.md`), with AutoCAD handles as
ids. Code: `src/T3LabCAD.Core/Preview.cs` (AutoCAD side), `src/T3LabCAD.Core/PreviewTokens.cs` (token store, argument hash,
change counter; the same code as the Revit add-in's), `src/T3LabCAD.Core/Auth.cs` (the token of wire protocol 1),
`Rpc.Execute`. `tests/preview_test` tests the parts without AutoCAD; `tests/mock_autocad.py` implements the contract
without AutoCAD for `tests/smoke_bridge.py`.

## Wire protocol 1 (auth token)

The add-in answers anyone on 127.0.0.1, so every request line must carry its token:

```json
{"id": 1, "method": "tools/call", "params": {...}, "auth": "<64 hex>"}
```

- When the server starts, the add-in writes a random token (32 bytes, 64 hex) to `%APPDATA%\T3LabCAD\auth_token`. A window
  that starts while another T3LabCAD already answers on 48900–48908 keeps the token in the file (all windows share it);
  otherwise it writes a new one. Clients read the file for every request (or again after `unauthorized`).
- `health` with the token: the full record plus `"protocol": 1, "auth_required": true, "authorized": true`,
  `"capabilities": ["dry_run"]` and `"preview": {"token_ttl_s": 900, "fidelity": "executed", "tools": [...]}`.
- `health` without it (or with a wrong one): only `app`, `version`, `pid`, `port`, `protocol`, `auth_required`,
  `"authorized": false`.
- Any other method without it: `{"id", "error": {"code": -32001, "error_code": "unauthorized", "message"}}`. Nothing ran.
- The bridge (`bridge/t3lab_cad_bridge.py`) and T3Lab Harness (`apps/core/src/hosts/client.ts`) send it; an add-in of
  protocol 0 (1.0.0 before this change, no `protocol` in health) ignores the field.

## Which tools

The write tools registered with `preview: true` (14): `add_entities`, `update_entities`, `delete_entities`,
`transform_entities`, `explode_entities`, `create_block`, `edit_geometry`, `replace_text`, `sync_block_attributes`,
`set_layer`, `delete_layer`, `set_group`, `entity_data`, `purge`. Only a write that runs in the call's one top-level
transaction (`tx`) can have it. Tools that send commands to the command line (`run_command`), write files, change views,
system variables or layouts, or work outside the transaction (xrefs, underlays, point clouds, import, layer states, page
setups, drawing properties, Civil 3D) have no preview.

Some calls of those tools cannot be previewed either, and answer `dry_run_unsupported` (nothing ran):
`block_file` (in `add_entities` / `create_block`: it inserts another drawing with `Database.Insert`), and `set_layer` with
`make_current` (CLAYER) or `linetype` (may load a .lin file).

`replace_text` and `purge` had a report-only `dry_run` of their own: `dry_run=true` is now the preview (the change runs and
is aborted, so the answer has the change rows as well as the counts) and still changes nothing.

How a client finds out:

- **Per tool:** the tool's `inputSchema.properties` lists `dry_run` and `preview_token` (tools/list and
  `bridge/tools_snapshot.json`). This is the source of truth.
- **Add-in (wire `health`, with the token):** `"capabilities": ["dry_run"]` and `"preview": {...}`.
- **MCP `initialize` (bridge):** `capabilities.experimental["t3lab/reviewBeforeApply"]`.

`dry_run` or `preview_token` sent to any other write tool is refused before anything runs (`dry_run_unsupported`).

**Bridge guard.** The bridge forwards `dry_run` / `preview_token` only to an add-in whose live `health` lists `dry_run`.
To an older add-in it answers `dry_run_unsupported` itself: add-in 1.0.0 ignores arguments it does not know and would
take `dry_run: true` as nothing and **write**. A tool's own report-only `dry_run` of 1.0.0 (listed without
`preview_token`) still goes through.

## 1. Preview: the tool's arguments plus `"dry_run": true`

The add-in runs the tool for real in its one top-level transaction (under the document lock, in the pinned drawing if
`autocad_document` is given), reads what the transaction created, changed and erased (`Transaction.GetAllObjects`, and the
`Database` events `ObjectAppended` / `ObjectModified` / `ObjectErased`), reads the "after" values, **aborts** the
transaction, and reads the "before" values. The answer is the tool's own result plus:

```json
{
  "dry_run": true,
  "tool": "update_entities",
  "preview_fidelity": "executed",
  "changes": [
    {"id": "2F1", "category": "LINE", "name": "A-WALL", "field": "Layer", "before": "0", "after": "A-WALL"},
    {"id": "2F4", "category": "TEXT", "name": "PHÒNG KHÁCH", "field": "Text", "before": "P.KHÁCH", "after": "PHÒNG KHÁCH"},
    {"id": "301", "category": "CIRCLE", "name": "0", "field": "exists", "before": false, "after": true},
    {"id": "2A0", "category": "LWPOLYLINE", "name": "0", "field": "exists", "before": true, "after": false}
  ],
  "changes_total": 4,
  "warnings": [{"message": "skipped on locked layers: 2", "ids": []}],
  "errors": [{"id": "ZZ", "field": null, "message": "No object with handle 'ZZ' in this drawing."}],
  "effects": {"created": 1, "modified": 2, "deleted": 1},
  "can_apply": true,
  "preview_token": "pv1:<64 hex>",
  "expires_in_s": 900,
  "undo_name": "T3Lab: Update entities",
  "note": "Nothing was changed. …"
}
```

- `changes`: one row per object and field. `id` is the handle (text). Fields: `Layer`, `Color`, `Linetype`, `Lineweight`,
  `Visible`, `Text`, geometry of common entities (`Start`, `End`, `Center`, `Radius`, `Vertices`, `Position`, `Rotation`,
  `Scale`, `Height`, …), `Extents` of any entity, layer properties (`On`, `Frozen`, `Locked`, `Plot`, …), block, group,
  xrecord and xdata values, or `exists` for a created (`false → true`) or erased (`true → false`) object. Numbers rounded
  to 4 decimals, angles in degrees. Dictionaries and indexes AutoCAD updates on the side are not listed. At most 5000 rows
  (`changes_total` counts all); at most 2000 modified objects are compared.
- Handles of **created** objects are provisional (the apply's answer has the real ones).
- `errors`: per-object failures the tool reports (the others still change), or one row with `id: null` when the whole
  call would fail. Then `can_apply` is false and `preview_token` is null.
- `dry_run` wins over `preview_token` when both are sent (the token is then not used up).
- A preview changes nothing, so it is allowed while the user paused AI changes on the Agent Cursors bar, and Agent Cursors
  shows it as a read.

## 2. Apply: the same tool, the same arguments, plus `"preview_token"`

The add-in redeems the token and runs the call once, as one transaction committed under the document lock (one undo
step, as every write of this add-in). The answer is the tool's result plus `"applied_preview": true`, `preview_fidelity`,
`changes` (the reviewed rows; created objects with their real handles), `changes_total`, `warnings`, `errors`,
`effects`, `undo_name` and `verify`:

```json
"verify": {"checked": 3, "matched": 3, "mismatched": [], "outcome": "verified"}
```

`verify` reads every previewed row again after the commit and compares it with its `after` (erased objects must be gone;
the number of created objects must match). `partial` lists up to 200 `{id, field, expected, actual}`.

The token is opaque (`pv1:` + 64 random hex), kept in memory by the add-in, and:

| Bound to / rule | Refused with `reason` |
|---|---|
| unknown (never issued, or AutoCAD / the add-in restarted) | `unknown_token` |
| single use: applied, or refused once | `already_used` |
| lifetime 15 minutes (`token_ttl_s`) | `expired` |
| the same tool | `other_tool` |
| the same drawing (full path, or `unsaved:<name>`) | `other_document` |
| the same arguments: SHA-256 of the canonical JSON (keys lower-cased and sorted, nulls, `dry_run`, `preview_token` and `autocad_document` left out) | `arguments_changed` |
| the drawing did not change since the preview | `model_changed` |

"Changed" is either of:

- the drawing's **change counter**: the `Database` events `ObjectAppended`, `ObjectModified` and `ObjectErased` (any change
  by the person, a command, another add-in or another AI call; not the preview's own run and abort) and the end of `U`,
  `UNDO`, `REDO`, `MREDO`. Closing the drawing, or opening it again (a new Database), starts a new generation.
- the **fingerprint**: SHA-256 of the current values of every object the preview touched (modified and erased), read
  again at apply. It catches a change to those objects even where AutoCAD raised no event.

The reason words are the Revit add-in's (`PreviewTokens.Reason`).

A refusal is an error result, and nothing ran:

```json
{"error_code": "stale_preview", "reason": "model_changed", "message": "'Plan.dwg' changed since the preview of update_entities. Nothing was changed.",
 "retryable": true, "nothing_ran": true, "hint": "Call the tool again with dry_run=true, show the new changes, then apply with the new preview_token."}
```

```json
{"error_code": "dry_run_unsupported", "message": "run_command has no review before apply (dry_run is not one of its arguments). Nothing was run.",
 "retryable": false, "nothing_ran": true, "hint": "Call it without dry_run / preview_token after the user agreed to the change."}
```

## 3. Without a token

A call without `dry_run` and `preview_token` runs as before (older clients keep working). The token is how a client
proves the person saw the change; the add-in does not require it.

## Not verified inside AutoCAD (NEEDS VERIFICATION)

CI builds every series (R24, R25, R26) and runs `tests/preview_test` and `tests/smoke_bridge.py`, none with AutoCAD.
To test in AutoCAD (2022–2024, 2025–2026 and 2027):

- `Transaction.Abort` of the top-level transaction rolls back everything each of the 14 tools did, including its nested
  transactions and `DeepCloneObjects` (`create_block`, `transform_entities` copy / array), and leaves no entry in the
  undo list (`U` after a preview must undo the change before it, not "nothing").
- `Transaction.GetAllObjects` returns the objects of committed nested transactions (`update_entities` uses one per
  entity); the `Database` events add what it misses.
- The `Database` events fire for the person's edits and for `U` / `UNDO`; a zoom or pan does not modify objects (else every
  zoom makes previews stale; safe, but annoying).
- One apply is one `U` (also with a regen), and what the undo list shows for it (`undo_name` is the tool title).
- The token file: written at start, shared by two AutoCAD windows, readable by the user only (it relies on the default
  ACL of `%APPDATA%`).
- The change list of each tool reads well (fields, names, no noise rows).
