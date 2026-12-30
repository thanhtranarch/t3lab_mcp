"""Offline test of tests/smoke_live.py: its checks run on a stand-in for Revit, so a mistake in the script shows here.

    python -I tests/test_smoke_live.py

It proves the script, not Revit: on a stand-in that keeps the rules every check passes; on one that breaks a rule the matching
check fails; every call has arguments of the real tools (bridge/tools_snapshot.json); every write is pinned to the new model; without that model nothing is written.
"""
import contextlib
import hashlib
import importlib.util
import io
import json
import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("smoke_live", os.path.join(HERE, "smoke_live.py"))
live = importlib.util.module_from_spec(spec)
spec.loader.exec_module(live)

USER = {"title": "Tower", "path": "C:/work/Tower.rvt", "active": True, "modified": False}
READS = {"get_revit_context", "query_elements", "list_views", "export_image", "get_element_info", "list_types", "read_back"}
fails = []


def check(label, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> {}".format(detail)))
    if not ok:
        fails.append(label)


class Revit:
    """One model of levels, walls, doors and types behind Bridge.call; `broken` names the rule it does not keep."""

    def __init__(self, broken=None, model=True, doors=True):
        self.broken, self.user, self.doors = broken, dict(USER) if model else None, doors
        self.scratch, self.items, self.next, self.changes = None, {}, 100, 0
        self.tokens, self.used, self.log = {}, set(), []

    def call(self, tool, args):
        self.log.append((tool, dict(args)))
        assert args.pop("revit_port") == 49001
        pin = args.pop("revit_document", None)
        assert pin is None or self.scratch and pin == self.scratch["path"], "unknown model " + str(pin)
        return getattr(self, "t_" + tool)(args)

    @staticmethod
    def ok(**d):
        return True, d, [{"type": "text"}]

    @staticmethod
    def no(code, **d):
        return False, dict(d, error_code=code, nothing_ran=True), [{"type": "text"}]

    # ---- reads

    def t_get_revit_context(self, a):
        d = {"addin": "T3LabRevit test", "revit": "Autodesk Revit 2025", "documents": [dict(m) for m in (self.user, self.scratch) if m]}
        if self.user:
            d["active_view"] = {"id": 1}
        return self.ok(**d)

    def t_list_views(self, a):
        return self.ok(views=[])

    def t_export_image(self, a):
        return True, {}, [{"type": "image"}]

    def t_query_elements(self, a):
        rows = [dict(e, id=i, values={live.COMMENTS: e.get("comments")}) for i, e in self.items.items() if e["kind"] == a.get("class")
                and a.get("name_contains", "") in e.get("name", "")]
        return self.ok(total=len(rows), elements=rows)

    def t_read_back(self, a):
        return self.ok(items=[{"exists": i["element_id"] in self.items} for i in a["items"]])

    def t_get_element_info(self, a):
        return self.ok(elements=[{"family": "Basic Wall", "type": "Generic", "location": {"start": self.items[i]["start"]}} for i in a["element_ids"]])

    def t_list_types(self, a):
        return self.ok(types=[{"id": 7, "label": "Door: 900"}] if self.doors else [])

    # ---- the file

    def t_manage_document(self, a):
        if a["action"] == "new":
            open(a["path"], "w").close()
            self.scratch = {"title": "T3Lab smoke", "path": a["path"], "active": self.broken == "background", "modified": False}
            return self.ok(created=a["path"], title="T3Lab smoke", background=True)
        assert a["action"] == "close" and a["save"] is False and a["title"] == self.scratch["path"]
        self.scratch = None
        if self.broken == "user model":
            self.user["modified"] = True
        return self.ok(ok=True)

    def t_send_code_to_revit(self, a):
        return self.ok(result=1) if self.broken == "script" or "socket" not in a["code"] else self.no("script_refused")

    def t_load_family(self, a):
        return self.no("dry_run_unsupported")

    # ---- writes: plan() says what a call creates, sets and deletes

    def add(self, **e):
        self.next += 1
        return self.next, e

    def plan(self, tool, a):
        new, put, gone = [], {}, []
        if tool == "create_levels":
            new = [self.add(kind="Level", name=v["name"]) for v in a["levels"]]
        elif tool == "create_grids":
            new = [self.add(kind="Grid")]
        elif tool == "create_walls":
            new = [self.add(kind="Wall", comments="", start=[0, 0], type=a.get("type")) for _ in a.get("points") or a["walls"]]
        elif tool == "place_family_instance":
            new = [self.add(kind="Door", host=a["host_id"])]
        elif tool == "set_parameter":
            put = {i: dict(self.items[i], comments=a["values"][live.COMMENTS]) for i in a["element_ids"]}
        elif tool == "transform_elements":
            put = {i: dict(self.items[i], start=[c + v for c, v in zip(self.items[i]["start"], a["vector"])]) for i in a["element_ids"]}
        elif tool == "delete_elements":
            gone = a["element_ids"] + [i for i, e in self.items.items() if e.get("host") in a["element_ids"]]
        elif a["action"] == "duplicate":
            new = [self.add(kind="WallType", name=a["new_name"])]
        else:
            gone = [int(t) for t in a["types"]] + [i for i, e in self.items.items() if e.get("type") == "Basic Wall: T3 smoke type"]
        return new, put, gone

    def write(self, tool, a):
        token, dry, allow = a.pop("preview_token", None), a.pop("dry_run", False), a.pop("allow_delete", False)
        digest = hashlib.sha256(json.dumps([tool, a], sort_keys=True).encode()).hexdigest()
        reviewed = token is not None
        if reviewed:
            ticket = self.tokens.pop(token, None)
            reason = "already_used" if ticket is None else "arguments_changed" if ticket[0] != digest else \
                "model_changed" if ticket[1] != self.changes else None
            if reason and self.broken != reason:
                return self.no("stale_preview", reason=reason)
        new, put, gone = self.plan(tool, a)
        rows = [{"elementId": i, "field": "exists", "after": True} for i, _ in new] + [{"elementId": i, "field": "x", "after": 1} for i in put]
        rows += [{"elementId": i, "field": "exists", "after": False} for i in (gone[:1] if self.broken == "hidden rows" else gone)]
        if dry:
            token = "pv1:{:064x}".format(len(self.log))
            self.tokens[token] = (digest, self.changes)
            if self.broken != "dry run writes":
                return self.ok(dry_run=True, can_apply=True, preview_token=token, changes=rows, changes_total=len(rows))
        named = a.get("element_ids") or [int(t) for t in a.get("types", [])]
        hidden = [i for i in gone if i not in named]
        if hidden and not reviewed and not allow and self.broken != "guard":
            return self.no("delete_needs_consent", deleted_total=len(hidden), by_category=[{"category": "Doors", "count": len(hidden)}])
        if self.broken != "lost write" or tool != "set_parameter":
            self.items.update(new)
            self.items.update(put)
        for i in gone:
            self.items.pop(i, None)
        self.changes += 1
        d = {"created": len(new), "element_ids": [i for i, _ in new], "model_changes": {"effects": {"created": len(new)}, "verify": {"outcome": "verified"}},
             "type_id": new[0][0] if new else None, "type": "Basic Wall: T3 smoke type"}
        if dry:
            d.update(dry_run=True, can_apply=True, preview_token=token, changes=rows, changes_total=len(rows))
        if reviewed:
            d.update(applied_preview=True, verify={"outcome": "partial" if self.broken == "lost write" else "verified"})
        return self.ok(**d)

    def __getattr__(self, name):
        if name.startswith("t_"):
            return lambda a: self.write(name[2:], a)
        raise AttributeError(name)


def run(**options):
    revit = Revit(**options)
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        result = live.Run(revit, {"port": 49001, "revit": "2025 (test)", "version": "test"}, with_code=True).run()
    return revit, result, out.getvalue()


def failed(result):
    return [label for state, label, _ in result.rows if state == "FAIL"]


revit, result, text = run()
check("a Revit that keeps the rules: every check passes", not failed(result) and all(r[0] == "PASS" for r in result.rows), text)
check("the year comes from the Revit version", result.year == "2025", result.year)
unpinned = [(t, a) for t, a in revit.log if t not in READS | {"manage_document", "send_code_to_revit"} and "revit_document" not in a]
check("every write is pinned to the new model", not unpinned, unpinned)
code = [a for t, a in revit.log if t == "send_code_to_revit"]
check("code on the open model only reads", all(a.get("transaction") is False or "socket" in a["code"] for a in code), code)
with open(os.path.join(HERE, "..", "bridge", "tools_snapshot.json"), encoding="utf-8") as f:
    schemas = {t["name"]: t["inputSchema"] for t in json.load(f)["tools"]}
wrong = [(t, k) for t, a in revit.log for k in a if k not in set(schemas[t]["properties"]) | {"revit_port"}
         and not (t == "load_family" and k == "dry_run")]
missing = [(t, k) for t, a in revit.log for k in schemas[t].get("required", []) if k not in a]
check("every argument is one the add-in's tools have", not wrong and not missing, [wrong, missing])
files = {a["path"] for t, a in revit.log if t == "manage_document" and a["action"] == "new"}
check("one new model, closed, its file and folder deleted", len(files) == 1 and revit.scratch is None
      and not any(os.path.exists(os.path.dirname(f)) for f in files), files)

for broken, expected in [("dry run writes", "create_levels: the dry run made no level"), ("already_used", "a used token"),
                         ("arguments_changed", "other arguments than the preview"), ("model_changed", "the model changed since the preview"),
                         ("lost write", "set_parameter: the new value is in the model"), ("guard", "delete guard, a wall with a door"),
                         ("hidden rows", "the dry run lists the door too"), ("script", "network code is refused"),
                         ("user model", "your open models are as they were")]:
    _, result, text = run(broken=broken)
    check("broken ({}): the check fails".format(broken), any(expected in f for f in failed(result)), text)

revit, result, text = run(broken="background")
written = [t for t, a in revit.log if t not in READS | {"manage_document", "send_code_to_revit"}]
check("the new model became the active one: FAIL and nothing is written", failed(result) and not written and revit.scratch is None, [written, text])

_, result, text = run(model=False, doors=False)
skipped = [label for state, label, _ in result.rows if state == "SKIP"]
check("no model open, no door family: those checks are skipped, the rest pass", not failed(result) and len(skipped) == 2, text)

with tempfile.TemporaryDirectory() as folder:
    path = live.report(result, folder)
    with open(path, encoding="utf-8") as f:
        text = f.read()
    check("--report writes one file per Revit year", path.endswith("-revit2025-smoke.md") and text.count("\n| PASS |") > 20, text)

print("\n{}".format("all ok" if not fails else "{} FAILED: {}".format(len(fails), fails)))
sys.exit(1 if fails else 0)
