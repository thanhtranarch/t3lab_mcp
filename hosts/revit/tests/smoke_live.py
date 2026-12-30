"""Live test through the bridge against every running Revit that has the T3Lab Revit MCP add-in.

    python -I tests/smoke_live.py                    every Revit that is open, one after another
    python -I tests/smoke_live.py --year=2025        only that year
    python -I tests/smoke_live.py --report=<folder>  also a results file per Revit: <folder>/<date>-revit<year>-smoke.md
    python -I tests/smoke_live.py --with-code        also run one read-only Python line on the model that is open

Open Revit first (several years at once is fine); a model does not have to be open. The model you have open is only READ.
Every write goes to a NEW model made in the background (no window, your view does not switch) in %TEMP%, pinned with
revit_document on every call, closed without saving and deleted at the end.

What it proves per Revit year (docs/revit-test-checklist.md keeps the parts that need a person: the Undo list, the Harness
cards, sync): review before apply (a dry run changes nothing, the token applies it once, stale tokens are refused), the
read-back after a write, the delete guard. tests/test_smoke_live.py runs these checks on a stand-in, without Revit.
Exit code: 0 all passed, 1 something failed, 2 no Revit to test.
"""
import datetime
import json
import os
import subprocess
import sys
import tempfile
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BRIDGE = os.path.join(ROOT, "bridge", "t3lab_revit_bridge.py")
COMMENTS = "ALL_MODEL_INSTANCE_COMMENTS"        # built-in names: the same in every language of Revit


class Bridge:
    """The MCP bridge as an AI app starts it; tier and blocked tools of MCP Connection do not apply to this test."""

    def __init__(self):
        self.proc = subprocess.Popen([sys.executable, "-I", BRIDGE, "--tier=experimental", "--deny=", "--agent=smoke-live"],
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.n = 0
        self.request("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "smoke-live", "version": "1"}})

    def request(self, method, params=None):
        self.n += 1
        self.proc.stdin.write((json.dumps({"jsonrpc": "2.0", "id": self.n, "method": method, "params": params or {}}) + "\n").encode())
        self.proc.stdin.flush()
        while True:
            line = self.proc.stdout.readline()
            if not line:
                raise RuntimeError("the bridge stopped")
            reply = json.loads(line)
            if reply.get("id") == self.n:
                return reply

    def call(self, tool, args):
        """(True when it worked, the JSON of the answer or its text, the content blocks)."""
        result = self.request("tools/call", {"name": tool, "arguments": args}).get("result") or {}
        blocks = result.get("content") or []
        text = next((b["text"] for b in blocks if b.get("type") == "text"), "")
        try:
            data = json.loads(text)
        except ValueError:
            data = text
        return not result.get("isError"), data, blocks

    def close(self):
        self.proc.stdin.close()
        self.proc.wait(10)


class Run:
    """The checks on one Revit."""

    def __init__(self, bridge, info, with_code=False):
        self.bridge, self.info, self.with_code = bridge, info, with_code
        self.port = info["port"]
        self.scratch = None         # the path of the new model: no write without it
        self.box = None             # the ids of the 4 walls
        self.seconds = 0
        self.rows = []              # (PASS / FAIL / SKIP, label, detail)

    # ---- calls

    def read(self, tool, **args):
        return self.bridge.call(tool, dict(args, revit_port=self.port))

    def write(self, tool, **args):
        """A write, always in the new model."""
        if not self.scratch:
            raise RuntimeError("no new model: {} was not sent".format(tool))
        return self.bridge.call(tool, dict(args, revit_port=self.port, revit_document=self.scratch))

    def look(self, tool, **args):
        """A read in the new model."""
        return self.write(tool, **args)

    # ---- results

    def add(self, state, label, detail=""):
        text = detail if isinstance(detail, str) else json.dumps(detail, ensure_ascii=False)
        self.rows.append((state, label, "" if state == "PASS" else text[:600]))
        print("{} {}{}".format(state, label, "" if state == "PASS" or not text else "  -> " + text[:600]), flush=True)

    def check(self, label, condition, detail=""):
        self.add("PASS" if condition else "FAIL", label, detail)
        return bool(condition)

    def part(self, function):
        """One group of checks: an unexpected answer fails it, the next group still runs."""
        try:
            function()
        except Exception as ex:  # noqa: BLE001 (whatever Revit answered, the clean-up must still run)
            self.add("FAIL", "{}: stopped".format(function.__name__), "{}: {}".format(type(ex).__name__, ex))

    # ---- the new model as it is now

    def exists(self, ids):
        ok, d, _ = self.look("read_back", items=[{"element_id": i, "field": "exists"} for i in ids])
        return [x["exists"] for x in d["items"]] if ok else [d]

    def comments(self, element):
        ok, d, _ = self.look("query_elements", **{"class": "Wall", "fields": [COMMENTS]})
        return next((e["values"][COMMENTS] or "" for e in d["elements"] if e["id"] == element), None) if ok else d

    def models(self):
        ok, d, _ = self.read("get_revit_context")
        if not ok:
            raise RuntimeError("get_revit_context: {}".format(d))
        return {m["path"] or m["title"]: m for m in d["documents"]}, d

    # ---- the checks

    def run(self):
        started = time.time()
        folder = tempfile.mkdtemp(prefix="t3lab_revit_live_")
        try:
            before, context = self.models()
            self.check("get_revit_context ({})".format(context.get("revit")), "T3LabRevit" in str(context.get("addin")), context)
            self.part(self.your_model)
            path = os.path.join(folder, "T3Lab smoke {}.rvt".format(self.year))
            self.new_model(path, before)
            if self.scratch:
                for group in (self.levels, self.walls, self.parameters, self.stale_tokens, self.move, self.hidden_delete, self.type_delete,
                              self.refusals):
                    self.part(group)
                self.close_model()
            after, _ = self.models()
            self.check("your open models are as they were", self.state(before) == self.state(after), [self.state(before), self.state(after)])
        except Exception as ex:  # noqa: BLE001
            self.add("FAIL", "stopped", "{}: {}".format(type(ex).__name__, ex))
        self.remove(folder)
        self.seconds = time.time() - started
        return self

    @property
    def year(self):
        text = str(self.info.get("revit") or "")
        return next((w for w in text.split() if w[:2] == "20" and w[:4].isdigit()), text or "unknown")[:4]

    @staticmethod
    def state(models):
        return sorted((k, m["active"], m["modified"]) for k, m in models.items() if "T3Lab smoke" not in k)

    def your_model(self):
        ok, d, _ = self.read("get_revit_context")
        if not d.get("active_view"):
            return self.add("SKIP", "reads in your open model", "no model is open")
        ok, d, _ = self.read("query_elements", detail="count")
        self.check("query_elements: counts per category", ok and d["total"] >= 0, d)
        ok, d, _ = self.read("list_views")
        self.check("list_views", ok, d)
        ok, d, blocks = self.read("export_image", pixels=600)
        self.check("export_image: a picture of the active view", ok and any(b.get("type") == "image" for b in blocks), d)
        if not self.with_code:
            return self.add("SKIP", "send_code_to_revit, reading only", "runs on the open model: add --with-code")
        ok, d, _ = self.read("send_code_to_revit", purpose="smoke test: read the title", transaction=False, code="result = doc.Title")
        self.check("send_code_to_revit, reading only", ok and d.get("result"), d)

    def new_model(self, path, before):
        ok, d, _ = self.read("manage_document", action="new", path=path, background=True)
        if not self.check("new model in the background", ok and d.get("background") is True and d.get("created"), d):
            return
        now, _ = self.models()
        mine = [m for m in now.values() if (m["path"] or "").lower() == d["created"].lower()]
        active = [k for k, m in now.items() if m["active"]] == [k for k, m in before.items() if m["active"]]
        if self.check("it has no window and your model stayed active", len(mine) == 1 and not mine[0]["active"] and active, now):
            self.scratch = d["created"]
        else:
            self.read("manage_document", action="close", title=d["created"], save=False)

    def close_model(self):
        ok, d, _ = self.read("manage_document", action="close", title=self.scratch, save=False)
        self.check("the new model is closed without saving", ok and d.get("ok"), d)

    def remove(self, folder):
        for _ in range(10):         # Revit lets go of the file a moment after closing
            try:
                for name in os.listdir(folder):
                    os.remove(os.path.join(folder, name))
                os.rmdir(folder)
                return
            except OSError:
                time.sleep(0.5)
        self.add("SKIP", "temporary files", "still in use, delete by hand: " + folder)

    def preview(self, tool, **args):
        """The dry run of a write; None (and a FAIL) when it gives no token."""
        ok, d, _ = self.write(tool, dry_run=True, **args)
        fine = ok and d.get("dry_run") is True and d.get("can_apply") is True and str(d.get("preview_token")).startswith("pv1:")
        self.check("{}: dry run gives changes and a token".format(tool), fine and d["changes_total"] >= 1, d)
        return d if fine else None

    def applied(self, tool, pv, **args):
        ok, d, _ = self.write(tool, preview_token=pv["preview_token"], **args)
        self.check("{}: the token applies it".format(tool), ok and d.get("applied_preview") is True, d)
        return d if ok else None

    def levels(self):
        args = {"levels": [{"name": "T3 smoke", "elevation": 9000}]}
        count = lambda: self.look("query_elements", **{"class": "Level", "name_contains": "T3 smoke"})[1]["total"]  # noqa: E731
        pv = self.preview("create_levels", **args)
        self.check("create_levels: the dry run made no level", count() == 0, count())
        if pv and self.applied("create_levels", pv, **args):
            self.check("create_levels: one level after the apply", count() == 1, count())

    def walls(self):
        args = {"points": [[0, 0], [6000, 0], [6000, 4000], [0, 4000]], "closed": True, "level": "T3 smoke", "height": 3000}
        ok, d, _ = self.write("create_walls", **args)
        if self.check("create_walls: 4 walls", ok and d.get("created") == 4, d):
            self.box = d["element_ids"]
            changes = d.get("model_changes") or {}
            self.check("a direct write answers what it created, read back", changes.get("effects", {}).get("created", 0) >= 4
                       and changes.get("verify", {}).get("outcome") == "verified", changes)

    def wall(self):
        if not self.box:
            raise RuntimeError("needs the 4 walls")
        return self.box[0]

    def parameters(self):
        wall = self.wall()
        args = {"element_ids": [wall], "values": {COMMENTS: "T3 smoke 1"}}
        pv = self.preview("set_parameter", **args)
        self.check("set_parameter: the dry run left the old value", self.comments(wall) == "", self.comments(wall))
        if not pv:
            return
        d = self.applied("set_parameter", pv, **args)
        self.check("set_parameter: the new value is in the model", self.comments(wall) == "T3 smoke 1", self.comments(wall))
        self.check("set_parameter: verify says verified", d and (d.get("verify") or {}).get("outcome") == "verified", d)
        self.refused("a used token", "already_used", "set_parameter", preview_token=pv["preview_token"], **args)

    def refused(self, label, reason, tool, **args):
        ok, d, _ = self.write(tool, **args)
        self.check("{}: refused ({})".format(label, reason), not ok and isinstance(d, dict) and d.get("error_code") == "stale_preview"
                   and d.get("reason") == reason and d.get("nothing_ran") is True, d)

    def stale_tokens(self):
        wall = self.wall()
        value = lambda text: {"element_ids": [wall], "values": {COMMENTS: text}}  # noqa: E731
        was = self.comments(wall)
        pv = self.preview("set_parameter", **value("T3 smoke 2"))
        if pv:
            self.refused("other arguments than the preview", "arguments_changed", "set_parameter", preview_token=pv["preview_token"], **value("other"))
        pv = self.preview("set_parameter", **value("T3 smoke 3"))
        ok, d, _ = self.write("create_grids", grids=[{"name": "T3", "start": [-1000, -1000], "end": [7000, -1000]}])
        self.check("create_grids", ok, d)
        if pv:
            self.refused("the model changed since the preview", "model_changed", "set_parameter", preview_token=pv["preview_token"],
                         **value("T3 smoke 3"))
        self.check("the refused calls changed nothing", self.comments(wall) == was, self.comments(wall))

    def move(self):
        wall = self.wall()

        def start():
            ok, d, _ = self.look("get_element_info", element_ids=[wall], parameters=False)
            return d["elements"][0]["location"]["start"] if ok else d
        a = start()
        ok, d, _ = self.write("transform_elements", element_ids=[wall], operation="move", vector=[0, -500])
        b = start()
        self.check("transform_elements: moved 500 mm", ok and abs((a[1] - b[1]) - 500) < 1, [a, b, d])

    def consent(self, label, tool, victims, **args):
        """A call that would also delete elements it does not name: refused, and everything is still there."""
        ok, d, _ = self.write(tool, **args)
        self.check("{}: refused, it needs consent".format(label), not ok and isinstance(d, dict) and d.get("error_code") == "delete_needs_consent"
                   and d.get("deleted_total", 0) >= 1 and d.get("by_category"), d)
        self.check("{}: nothing was deleted".format(label), self.exists(victims) == [True] * len(victims), self.exists(victims))

    def hidden_delete(self):
        wall = self.wall()
        ok, d, _ = self.look("list_types", category="OST_Doors", limit=1)
        if not ok or not d["types"]:
            return self.add("SKIP", "delete guard, a wall with a door", "the template has no door family")
        ok, d, _ = self.write("place_family_instance", type=str(d["types"][0]["id"]), points=[[3000, -500]], host_id=wall, level="T3 smoke")
        if not self.check("place_family_instance: a door in the wall", ok and d.get("created") == 1, d):
            return
        both = [wall] + d["element_ids"]
        self.consent("delete guard, a wall with a door", "delete_elements", both, element_ids=[wall])
        pv = self.preview("delete_elements", element_ids=[wall])
        if pv:
            gone = {c["elementId"] for c in pv["changes"] if c["field"] == "exists" and c["after"] is False}
            self.check("delete_elements: the dry run lists the door too", set(both) <= gone, pv)
            self.applied("delete_elements", pv, element_ids=[wall])
            self.check("delete_elements: both are gone after the apply", self.exists(both) == [False, False], self.exists(both))

    def type_delete(self):
        self.wall()
        ok, d, _ = self.look("get_element_info", element_ids=[self.box[1]], parameters=False)
        ok, d, _ = self.write("manage_types", action="duplicate", type="{family}: {type}".format(**d["elements"][0]), new_name="T3 smoke type")
        if not self.check("manage_types: a copy of the wall type", ok and d.get("type_id"), d):
            return
        args = {"action": "delete", "types": [str(d["type_id"])]}
        ok, d, _ = self.write("create_walls", walls=[{"start": [0, 9000], "end": [4000, 9000]}], type=d["type"], level="T3 smoke")
        if self.check("create_walls with that type", ok and d.get("created") == 1, d):
            wall = d["element_ids"]
            self.consent("delete guard, a type with a wall", "manage_types", wall, **args)
            ok, d, _ = self.write("manage_types", allow_delete=True, **args)
            self.check("allow_delete: the type and its wall are gone", ok and self.exists(wall) == [False], [d, self.exists(wall)])

    def refusals(self):
        # refused before Revit is asked to run anything, so also safe with your model active
        ok, d, _ = self.read("send_code_to_revit", purpose="smoke test: must be refused", code="import socket")
        self.check("send_code_to_revit: network code is refused", not ok and isinstance(d, dict) and d.get("error_code") == "script_refused"
                   and d.get("nothing_ran") is True, d)
        ok, d, _ = self.write("load_family", path="C:/none.rfa", dry_run=True)
        self.check("dry_run on a tool without preview is refused", not ok and isinstance(d, dict) and d.get("error_code") == "dry_run_unsupported", d)


def report(run, folder):
    today = datetime.date.today().isoformat()
    path = os.path.join(folder, "{}-revit{}-smoke.md".format(today, run.year))
    lines = ["# Revit {} smoke test: {}".format(run.year, today), "",
             "`python -I tests/smoke_live.py`, {:.0f} s. Revit {}, add-in {}.".format(run.seconds, run.info.get("revit"), run.info.get("version")), "",
             "| Result | Check | Notes |", "|---|---|---|"]
    lines += ["| {} | {} | {} |".format(s, label.replace("|", "/"), detail.replace("|", "/").replace("\n", " ")) for s, label, detail in run.rows]
    os.makedirs(folder, exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    return path


def main(argv):
    flags = dict((a[2:].split("=", 1) + [""])[:2] for a in argv if a.startswith("--"))
    unknown = set(flags) - {"year", "report", "with-code"}
    if unknown or any(not a.startswith("--") for a in argv):
        print(__doc__)
        return 2
    bridge = Bridge()
    try:
        ok, d, _ = bridge.call("list_revit_instances", {})
        instances = d["instances"] if ok else []
        runs = [Run(bridge, i, "with-code" in flags) for i in instances]
        runs = [r for r in runs if flags.get("year") in (None, "", r.year)]
        if not runs:
            print(d if not ok else "Revit {} is not running. Open: {}".format(flags.get("year"), ", ".join(str(i.get("revit")) for i in instances)))
            return 2
        for r in runs:
            print("\n== Revit {} (port {}, add-in {})".format(r.info.get("revit"), r.port, r.info.get("version")))
            r.run()
            if flags.get("report"):
                print("   " + report(r, flags["report"]))
    finally:
        bridge.close()
    print("\nRevit    passed  failed  skipped")
    for r in runs:
        n = [sum(1 for row in r.rows if row[0] == s) for s in ("PASS", "FAIL", "SKIP")]
        print("{:<8} {:>6}  {:>6}  {:>7}".format(r.year, *n))
    return 1 if any(row[0] == "FAIL" for r in runs for row in r.rows) else 0


if __name__ == "__main__":
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except AttributeError:
        pass
    sys.exit(main(sys.argv[1:]))
