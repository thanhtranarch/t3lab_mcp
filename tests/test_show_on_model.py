"""Show on model (Agent Cursors for Archicad), the parts without Archicad: which elements light up, in which colour, the
switch on the T3Lab Agent Bar (show_on_model.off) and the clear after SHOW_HOLD_S.

    python -I tests/test_show_on_model.py
"""
import os
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "bridge"))
sys.argv = sys.argv[:1]
import t3lab_archicad_bridge as b  # noqa: E402

failed = []


def check(label, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> " + str(detail)[:400]))
    if not ok:
        failed.append(label)


class FakeSlot:
    free = True

    def acquire(self, deadline):
        return FakeSlot.free

    def release(self):
        pass


def main():
    tools = {t["name"]: t for t in b.TOOLS}
    check("every write tool knows its action", all(t.get("action") for t in b.TOOLS if t["kind"] == "write"))
    cols = tools["create_columns"]
    check("create: the new elements", b.show_guids(cols, {"created": ["C-1", "C-2", "C-1"]}) == ["C-1", "C-2"])
    check("modify: the changed elements", b.show_guids(tools["move_elements"], {"changed_guids": ["W-1"]}) == ["W-1"])
    check("delete, read, view: nothing", not b.show_guids(tools["delete_elements"], {"deleted": 2}) and
          not b.show_guids(tools["get_status"], {"created": ["X"]}) and
          not b.show_guids(tools["highlight_elements"], {"created": ["X"]}))
    check("at most SHOW_MAX elements", len(b.show_guids(cols, {"created": ["G{}".format(i) for i in range(900)]})) == b.SHOW_MAX)

    calls, timers = [], []
    b.tapir = lambda name, params=None: calls.append(("tapir", name, params))
    b.tapir_on = lambda port, name, params=None, timeout=0: calls.append(("tapir_on", port, name, params))
    b.Slot = FakeSlot

    class Timer:
        def __init__(self, s, fn, args):
            self.s, self.fn, self.args = s, fn, args
            self.daemon = False

        def start(self):
            timers.append(self)
    b.threading.Timer = Timer
    b.State.current_port = 19723
    tmp = tempfile.mkdtemp()
    b.SHOW_ON_MODEL_OFF = os.path.join(tmp, "show_on_model.off")

    b.show_on_model(cols, {"created": ["C-1"]})
    check("a create lights up green, no grey over the rest", calls and calls[0][1] == "HighlightElements" and
          calls[0][2]["highlightedColors"] == [[46, 154, 65, 255]] and "nonHighlightedColor" not in calls[0][2], calls)
    check("cleared after SHOW_HOLD_S", len(timers) == 1 and timers[0].s == b.SHOW_HOLD_S and timers[0].daemon, timers)
    t = timers.pop()
    t.fn(*t.args)
    check("the clear sends an empty highlight", calls[-1][:3] == ("tapir_on", 19723, "HighlightElements") and
          calls[-1][3]["elements"] == [], calls[-1])

    del calls[:]
    b.show_on_model(tools["move_elements"], {"changed_guids": ["W-1"]})
    gen = b.Shown.gen
    b.t_highlight({"guids": ["W-2"]})          # the AI's own highlight comes before the clear
    del calls[:]
    b.show_clear(gen, 19723, 0)
    check("a newer highlight_elements is not cleared", not calls, calls)
    timers.clear()

    FakeSlot.free = False
    b.show_on_model(cols, {"created": ["C-3"]})
    del calls[:]
    b.show_clear(b.Shown.gen, 19723, 0)
    check("Archicad busy: the clear tries again later, nothing sent now", not calls and timers and timers[-1].s == 2.0, timers)
    FakeSlot.free = True
    timers.clear()

    open(b.SHOW_ON_MODEL_OFF, "w").close()
    del calls[:]
    b.show_on_model(cols, {"created": ["C-4"]})
    check("Show on model off on the bar: nothing", not calls and not timers, calls)

    def broken(name, params=None):
        raise b.ArchicadError("Unknown Tapir command HighlightElements")
    os.remove(b.SHOW_ON_MODEL_OFF)
    b.tapir = broken
    try:
        b.show_on_model(cols, {"created": ["C-5"]})
        check("a Tapir without HighlightElements never fails the step", True)
    except Exception as ex:  # noqa: BLE001
        check("a Tapir without HighlightElements never fails the step", False, ex)

    print("\n{} failure(s)".format(len(failed)))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
