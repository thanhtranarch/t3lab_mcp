"""Stand-in for the T3LabCAD add-in: speaks the same line-JSON protocol on one port.

    python -I tests/mock_autocad.py 49900

Tools: get_status (read, echo), update_entities (trusted, echo), run_command (experimental, echo),
fail (isError result), busy (the add-in's autocad_busy refusal). Used by tests/smoke_bridge.py.

Wire protocol 1 as the add-in (Auth.cs): writes a random token to %APPDATA%/T3LabCAD/auth_token at start, answers health
without it with the short record (authorized: false) and refuses everything else with -32001 / unauthorized.
Review before apply as the add-in (Preview.cs, docs/review-before-apply.md): health lists capabilities ["dry_run"];
set_text works on a small drawing held here, with dry_run (preview, nothing changes) and preview_token (apply, or the
stale_preview refusal); user_edit is a change by the person in AutoCAD; dry_run / preview_token on another write tool
answer dry_run_unsupported. The argument hash is ArgsHash.Canonical of PreviewTokens.cs (same test vector).

    T3LABCAD_MOCK_OLD=1   behave as add-in 1.0.0: protocol 0 (no token), no review before apply; set_text then WRITES
                          even with dry_run=true (what the bridge guard protects against).
"""

import hashlib
import json
import os
import secrets
import socketserver
import sys
import threading
import time

OLD = os.environ.get("T3LABCAD_MOCK_OLD") == "1"
IGNORED = ("dry_run", "preview_token", "autocad_document")
TOKEN_FILE = os.path.join(os.environ.get("APPDATA") or os.path.expanduser("~"), "T3LabCAD", "auth_token")

READ = {"readOnlyHint": True}
TOOLS = [
    {"name": "get_status", "description": "mock status", "inputSchema": {"type": "object", "properties": {}}, "annotations": READ},
    {"name": "update_entities", "description": "mock write", "inputSchema": {"type": "object", "properties": {}}, "annotations": {"readOnlyHint": False}},
    {"name": "run_command", "description": "mock command", "inputSchema": {"type": "object", "properties": {}}, "annotations": {"readOnlyHint": False}},
    {"name": "fail", "description": "always fails", "inputSchema": {"type": "object", "properties": {}}, "annotations": READ},
    {"name": "busy", "description": "always busy", "inputSchema": {"type": "object", "properties": {}}, "annotations": READ},
    # for the command line: typed parameters + the document pin, rows, the Agent Cursors control
    {"name": "set_values", "description": "Set values. Typed parameters", "annotations": {"readOnlyHint": False},
     "inputSchema": {"type": "object", "required": ["element_ids"], "properties": {
         "element_ids": {"type": "array", "items": {"type": "integer"}, "description": "ids"},
         "value": {"type": "string", "description": "value"}, "dry_run": {"type": "boolean", "description": "preview"},
         "mode": {"type": "string", "enum": ["a", "b"], "description": "mode"},
         "autocad_document": {"type": "string", "description": "document"}}}},
    {"name": "list_rows", "description": "Rows of things", "annotations": READ,
     "inputSchema": {"type": "object", "properties": {"limit": {"type": "integer", "description": "max"}}}},
    {"name": "agent_cursors", "description": "Agent Cursors bar", "annotations": {"readOnlyHint": False},
     "inputSchema": {"type": "object", "properties": {"action": {"type": "string", "enum": ["status", "on", "pause"], "description": "what"}}}},
    {"name": "set_text", "description": "Set the text of a TEXT entity", "annotations": {"readOnlyHint": False},
     "inputSchema": {"type": "object", "required": ["handle", "text"], "properties": {
         "handle": {"type": "string", "description": "handle"}, "text": {"type": "string", "description": "new text"},
         "dry_run": {"type": "boolean", "description": "preview"}, "preview_token": {"type": "string", "description": "apply"},
         "autocad_document": {"type": "string", "description": "document"}}}},
    {"name": "user_edit", "description": "test only: the person edits the drawing", "annotations": {"readOnlyHint": False},
     "inputSchema": {"type": "object", "properties": {}}},
    {"name": "get_texts", "description": "texts of the drawing", "annotations": READ, "inputSchema": {"type": "object", "properties": {}}},
]
if OLD:   # 1.0.0: no review before apply in the schemas
    for _t in TOOLS:
        if _t["name"] == "set_text":
            del _t["inputSchema"]["properties"]["dry_run"], _t["inputSchema"]["properties"]["preview_token"]


def canonical(value, top=True):
    """= ArgsHash.Canonical (PreviewTokens.cs): keys lower-cased and sorted, nulls and the preview switches left out."""
    if isinstance(value, dict):
        items = {}
        for k, v in value.items():
            if v is None or (top and k.lower() in IGNORED):
                continue
            items[k.lower()] = v
        return "{" + ",".join(string(k) + ":" + canonical(items[k], False) for k in sorted(items)) + "}"
    if isinstance(value, (list, tuple)):
        return "[" + ",".join(canonical(v, False) for v in value) + "]"
    if value is True or value is False:
        return "true" if value else "false"
    if value is None:
        return "null"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float):
        return str(int(value)) if value.is_integer() else repr(value)
    return string(str(value))


def string(s):
    out = []
    for ch in s:
        if ch in '"\\':
            out.append("\\" + ch)
        elif ord(ch) < 0x20:
            out.append("\\u{:04x}".format(ord(ch)))
        else:
            out.append(ch)
    return '"' + "".join(out) + '"'


def args_hash(args):
    return hashlib.sha256(canonical(args).encode("utf-8")).hexdigest()


class Drawing:
    """The mock's drawing: TEXT entities by handle, a change counter, and the preview tokens."""
    lock = threading.Lock()
    texts = {"1A": "old", "1B": "other"}
    changes = 0
    tokens = {}     # token -> {tool, hash, state, rows, expires}
    spent = {}      # token -> reason


def coded(code, message, **extra):
    body = {"error_code": code, "message": message, "retryable": code == "stale_preview", "nothing_ran": True}
    body.update(extra)
    return {"content": [{"type": "text", "text": json.dumps(body)}], "isError": True}


def ok(body):
    return {"content": [{"type": "text", "text": json.dumps(body)}]}


def set_text(args):
    handle, text = str(args.get("handle") or ""), args.get("text")
    dry = args.get("dry_run") is True
    token = args.get("preview_token")
    if OLD:   # 1.0.0 knows neither switch: it simply writes
        Drawing.texts[handle] = text
        Drawing.changes += 1
        return ok({"handle": handle, "text": text, "echo": args})
    if handle not in Drawing.texts:
        if dry:
            return ok({"dry_run": True, "tool": "set_text", "preview_fidelity": "executed", "changes": [], "changes_total": 0,
                       "warnings": [], "errors": [{"id": None, "field": None, "message": "No object with handle " + handle}],
                       "effects": {"created": 0, "modified": 0, "deleted": 0}, "can_apply": False, "preview_token": None})
        return {"content": [{"type": "text", "text": "No object with handle " + handle}], "isError": True}
    rows = [{"id": handle, "category": "TEXT", "name": Drawing.texts[handle], "field": "Text", "before": Drawing.texts[handle], "after": text}]
    if dry:
        tok = "pv1:" + secrets.token_hex(32)
        Drawing.tokens[tok] = {"tool": "set_text", "hash": args_hash(args), "state": Drawing.changes, "rows": rows, "expires": time.time() + 900}
        return ok({"handle": handle, "dry_run": True, "tool": "set_text", "preview_fidelity": "executed", "changes": rows,
                   "changes_total": 1, "warnings": [], "errors": [], "effects": {"created": 0, "modified": 1, "deleted": 0},
                   "can_apply": True, "preview_token": tok, "expires_in_s": 900, "undo_name": "T3Lab: Set text"})
    if token:
        ticket = Drawing.tokens.pop(token, None)
        if ticket is None:
            return coded("stale_preview", "unknown or used token", reason=Drawing.spent.get(token, "unknown_token"))
        Drawing.spent[token] = "already_used"
        reason = ("other_tool" if ticket["tool"] != "set_text" else "arguments_changed" if ticket["hash"] != args_hash(args)
                  else "model_changed" if ticket["state"] != Drawing.changes else None)
        if reason:
            return coded("stale_preview", "refused: " + reason, reason=reason)
    Drawing.texts[handle] = text
    Drawing.changes += 1
    body = {"handle": handle, "text": text}
    if token:
        body.update({"applied_preview": True, "preview_fidelity": "executed", "changes": rows, "changes_total": 1, "warnings": [],
                     "errors": [], "effects": {"created": 0, "modified": 1, "deleted": 0}, "undo_name": "T3Lab: Set text",
                     "verify": {"checked": 1, "matched": 1, "mismatched": [], "outcome": "verified"}})
    return ok(body)


def tool_call(params):
    name, args = params.get("name"), dict(params.get("arguments") or {})
    with Drawing.lock:
        if name == "set_text":
            return set_text(args)
        if name == "user_edit":
            Drawing.changes += 1
            return ok({"changes": Drawing.changes})
        if name == "get_texts":
            return ok({"texts": Drawing.texts, "changes": Drawing.changes})
        if not OLD and name in ("update_entities", "run_command") and (args.get("dry_run") is True or args.get("preview_token")):
            return coded("dry_run_unsupported", name + " has no review before apply. Nothing was run.")
    return None
BUSY = {"error_code": "autocad_busy", "message": "AutoCAD is busy with another AI call (add_entities for ChatGPT, 31 s so far). Nothing was run.",
        "retryable": True, "nothing_ran": True, "retry_after_s": 5, "ahead": 0,
        "running": {"agent": "ChatGPT", "tool": "add_entities", "running_s": 31.0, "state": "running"}}


class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        for line in self.rfile:
            try:
                req = json.loads(line)
            except ValueError:
                return
            method, params = req.get("method"), req.get("params") or {}
            authorized = OLD or req.get("auth") == TOKEN
            special = tool_call(params) if authorized and method == "tools/call" else None
            if method == "health":
                result = {"app": "T3LabCAD", "version": "mock", "pid": os.getpid(), "port": self.server.server_address[1]}
                if not OLD:
                    result.update({"protocol": 1, "auth_required": True, "authorized": authorized})
                if authorized:
                    result.update({"autocad": "mock", "active_document": "mock.dwg", "calls": 0, "queue": {"busy": False, "waiting": 0}})
                    if not OLD:
                        result.update({"capabilities": ["dry_run"], "preview": {"token_ttl_s": 900, "fidelity": "executed", "tools": ["set_text"]}})
            elif not authorized:
                self.wfile.write((json.dumps({"id": req.get("id"), "error": {"code": -32001, "error_code": "unauthorized",
                                                                              "message": "Missing or wrong auth token."}}) + "\n").encode())
                continue
            elif method == "tools/list":
                result = {"tools": TOOLS}
            elif method == "tools/call" and special is not None:
                result = special
            elif method == "tools/call":
                if params.get("name") == "fail":
                    result = {"content": [{"type": "text", "text": "mock failure"}], "isError": True}
                elif params.get("name") == "list_rows":
                    rows = [{"id": 1, "name": "L1", "extra": "x"}, {"id": 2, "name": "L2", "extra": "y"}]
                    result = {"content": [{"type": "text", "text": json.dumps({"count": 2, "rows": rows})}]}
                elif params.get("name") == "busy":
                    result = {"content": [{"type": "text", "text": json.dumps(BUSY)}], "isError": True}
                else:
                    text = json.dumps({"echo": params.get("arguments"), "client": params.get("client"), "tool": params.get("name"),
                                       "lane": params.get("lane"), "queue_wait_s": params.get("queue_wait_s"),
                                       "big": "x" * int((params.get("arguments") or {}).get("big", 0))})
                    result = {"content": [{"type": "text", "text": text}]}
            else:
                self.wfile.write((json.dumps({"id": req.get("id"), "error": {"code": -32601, "message": "nope"}}) + "\n").encode())
                continue
            self.wfile.write((json.dumps({"id": req.get("id"), "result": result}) + "\n").encode())


TOKEN = None if OLD else secrets.token_hex(32)

if __name__ == "__main__":
    port = int(sys.argv[1])
    if TOKEN:   # as Auth.Start: the token file the bridge and T3Lab Harness read
        os.makedirs(os.path.dirname(TOKEN_FILE), exist_ok=True)
        with open(TOKEN_FILE, "w", encoding="utf-8") as f:
            f.write(TOKEN)
    with socketserver.ThreadingTCPServer(("127.0.0.1", port), Handler) as server:
        server.daemon_threads = True
        print("mock on", port, flush=True)
        server.serve_forever()
