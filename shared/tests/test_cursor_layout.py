"""Agent Cursors on the model: the zoomed-out and many-agents rules (cursor_layout in bridge/t3lab_agent_bar.py, the same
rules as CursorLayout.cs in Revit / AutoCAD and T3Style.layout in SketchUp). Same file in all five T3Lab MCPs.

    python -I tests/test_cursor_layout.py            check the rules and tests/cursor_layout_cases.json
    python -I tests/test_cursor_layout.py --write    rewrite the expected results in cursor_layout_cases.json (after a rule change)

cursor_layout_cases.json is read by the Ruby test (SketchUp) and the C# preview_test (Revit, AutoCAD) too, so the three
languages give the same answer for the same screen."""

import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "bridge"))
import t3lab_agent_bar as bar  # noqa: E402

CASES = os.path.join(HERE, "cursor_layout_cases.json")
FAILS = []


def check(ok, what):
    print(("ok   " if ok else "FAIL ") + what)
    if not ok:
        FAILS.append(what)


def item(key, slot, x, y, target=-1, full=140, name=56):
    return {"key": key, "slot": slot, "x": x, "y": y, "target_px": target, "full_w": full, "name_w": name}


def boxes(items, chips):
    out = [(i["label_x"], i["label_y"], i["label_x"] + i["label_w"], i["label_y"] + bar.LABEL_H) for i in items if not i["in_chip"]]
    out += [(c["x"], c["y"], c["x"] + c["w"], c["y"] + bar.LABEL_H) for c in chips]
    return out


def overlaps(bs):
    return [(a, b) for n, a in enumerate(bs) for b in bs[n + 1:] if a[0] < b[2] and b[0] < a[2] and a[1] < b[3] and b[1] < a[3]]


def scenes():
    """Screens the rules must handle: (name, items, view_w, view_h)."""
    return [
        ("one agent, normal zoom", [item("claude", 0, 200, 150, 160)], 800, 500),
        ("one agent, zoomed out (element 20 px)", [item("claude", 0, 200, 150, 20)], 800, 500),
        ("one agent, far out (element 6 px)", [item("claude", 0, 200, 150, 6)], 800, 500),
        ("unknown size = full", [item("claude", 0, 200, 150, -1)], 800, 500),
        ("two agents apart", [item("claude", 0, 100, 100, 200), item("harness", 1, 500, 300, 200)], 800, 500),
        ("two agents on one spot: stacked", [item("claude", 0, 300, 200, 200), item("harness", 1, 306, 204, 200)], 800, 500),
        ("three zoomed out on one spot: chip", [item("claude", 0, 300, 200, 10), item("harness", 1, 305, 203, 10),
                                                 item("cursor", 2, 296, 210, 10)], 800, 500),
        ("four on one spot: chip", [item("a", 0, 300, 200, 200), item("b", 1, 302, 201, 200), item("c", 2, 304, 202, 200),
                                    item("d", 3, 306, 203, 200)], 800, 500),
        ("near but not one group: labels avoid each other", [item("claude", 0, 300, 200, 200), item("harness", 1, 300, 232, 200)],
         800, 500),
        ("at the right edge: label goes left", [item("claude", 0, 780, 200, 200)], 800, 500),
        ("at the bottom right corner: left above", [item("claude", 0, 780, 490, 200)], 800, 500),
        ("crowded row: some shorten", [item("a", 0, 100, 100, 200, 200), item("b", 1, 130, 112, 200, 200), item("c", 2, 160, 124, 200, 200),
                                       item("d", 3, 190, 100, 200, 200)], 400, 160),
    ]


def run_rules():
    for name, items, w, h in scenes():
        chips = bar.cursor_layout(items, w, h)
        bs = boxes(items, chips)
        check(not overlaps(bs), name + ": no two labels overlap")
    # thresholds
    check(bar.level_for(bar.FULL_LABEL_MIN_PX) == "full" and bar.level_for(bar.FULL_LABEL_MIN_PX - 0.1) == "name", "full / name threshold")
    check(bar.level_for(bar.NAME_LABEL_MIN_PX) == "name" and bar.level_for(bar.NAME_LABEL_MIN_PX - 0.1) == "initial", "name / initial threshold")
    check(bar.level_for(-1) == "full", "unknown size: full label")
    # one agent
    it = [item("claude", 0, 200, 150, 160)]
    bar.cursor_layout(it, 800, 500)
    check((it[0]["label_x"], it[0]["label_y"]) == (200 + bar.LABEL_DX, 150 + bar.LABEL_DY), "label right-below the tip")
    it = [item("claude", 0, 200, 150, 20)]
    bar.cursor_layout(it, 800, 500)
    check(it[0]["level"] == "name" and it[0]["label_w"] == 56, "zoomed out: name only")
    it = [item("claude", 0, 200, 150, 6)]
    bar.cursor_layout(it, 800, 500)
    check(it[0]["level"] == "initial" and it[0]["label_w"] == bar.LABEL_H, "far out: initial only")
    # stacking and fanning
    it = [item("claude", 0, 300, 200, 200), item("harness", 1, 306, 204, 200)]
    chips = bar.cursor_layout(it, 800, 500)
    check(not chips and it[1]["label_y"] - it[0]["label_y"] == bar.LABEL_H + bar.STACK_GAP, "two on one spot: labels stack")
    check(it[1]["x"] + it[1]["dart_dx"] - (it[0]["x"] + it[0]["dart_dx"]) == bar.FAN_PX, "two on one spot: darts fan out FAN_PX")
    it = [item("a", 0, 300, 200, 200), item("b", 1, 302, 201, 200), item("c", 2, 304, 202, 200), item("d", 3, 306, 203, 200)]
    chips = bar.cursor_layout(it, 800, 500)
    check(len(chips) == 1 and chips[0]["text"] == "4 agents" and all(i["in_chip"] for i in it), "four on one spot: one chip")
    it = [item("claude", 0, 300, 200, 10), item("harness", 1, 305, 203, 10)]
    chips = bar.cursor_layout(it, 800, 500)
    check(len(chips) == 1 and chips[0]["keys"] == ["claude", "harness"], "zoomed out pair: chip, not a stack")
    # edges
    it = [item("claude", 0, 780, 200, 200)]
    bar.cursor_layout(it, 800, 500)
    check(it[0]["label_x"] + it[0]["label_w"] <= 780, "right edge: label on the left")
    # slot stability: a newcomer never moves an agent that was there first
    a = [item("claude", 0, 300, 200, 200)]
    bar.cursor_layout(a, 800, 500)
    first = (a[0]["label_x"], a[0]["label_y"])
    b = [item("harness", 1, 300, 232, 200), item("claude", 0, 300, 200, 200)]
    bar.cursor_layout(b, 800, 500)
    c = next(i for i in b if i["key"] == "claude")
    check((c["label_x"], c["label_y"]) == first, "an agent keeps its place when another comes")


def strip(items, chips):
    keep = ("key", "level", "in_chip", "group", "dart_dx", "dart_dy", "label_x", "label_y", "label_w")
    return {"items": [{k: (round(i[k], 2) if isinstance(i.get(k), float) else i.get(k)) for k in keep} for i in items],
            "chips": [{k: (round(c[k], 2) if isinstance(c[k], float) else c[k]) for k in ("x", "y", "w", "text", "keys")} for c in chips]}


def run_cases(write):
    cases = []
    for name, items, w, h in scenes():
        given = [dict(i) for i in items]
        chips = bar.cursor_layout(items, w, h, chip_width=lambda t: len(t) * 6.2)
        cases.append({"name": name, "view_w": w, "view_h": h, "chip_char_px": 6.2, "given": given,
                      "expected": strip(sorted(items, key=lambda i: (i["slot"], i["key"])), chips)})
    if write:
        with open(CASES, "w", encoding="utf-8") as f:
            json.dump({"about": "Inputs and results of cursor_layout / CursorLayout.Arrange / T3Style.layout; written by "
                                "tests/test_cursor_layout.py --write. A chip's text is measured as chip_char_px per character.",
                       "cases": cases}, f, ensure_ascii=False, indent=1)
            f.write("\n")
        print("wrote " + CASES)
        return
    with open(CASES, "r", encoding="utf-8") as f:
        saved = json.load(f)["cases"]
    check(len(saved) == len(cases), "cursor_layout_cases.json has every scene")
    for want, got in zip(saved, cases):
        check(want["expected"] == got["expected"], "cases file: " + want["name"])


if __name__ == "__main__":
    run_rules()
    run_cases("--write" in sys.argv)
    print("{} failure(s)".format(len(FAILS)))
    sys.exit(1 if FAILS else 0)
