"""Every Tapir command the bridge calls exists in the Tapir versions we pin (no Archicad, no network).

    python -I tests/test_tapir_commands.py

Reads the command names out of bridge/t3lab_archicad_bridge.py (tapir("X"), tapir_on(port, "X"), tapir_renamed(("X", "Old")),
{"command": "X"} in a plan, "commandName": "X") and compares them with tests/tapir_commands.json, the names in Tapir's own
command definitions (scripts/update_tapir_commands.py). The mock cannot see a wrong name: it only knows what we taught it.
"""
import ast
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BRIDGE = os.path.join(ROOT, "bridge", "t3lab_archicad_bridge.py")
OLDEST = "2.2.0"        # the oldest Tapir with review before apply: every command the bridge uses is there
failed = []


def check(label, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> " + str(detail)[:600]))
    if not ok:
        failed.append(label)


def text(node):
    return node.value if isinstance(node, ast.Constant) and isinstance(node.value, str) else None


def commands(source):
    """({current name: [older names]}, [line of a call whose name is not a literal])."""
    used, unread = {}, []
    tree = ast.parse(source)
    skip = set()        # tapir / tapir_on / tapir_renamed pass a name on, archicad_command takes it from the AI
    for f in ast.walk(tree):
        if isinstance(f, ast.FunctionDef) and f.name in ("tapir", "tapir_on", "tapir_renamed", "t_command"):
            skip |= {id(n) for n in ast.walk(f)}
    for n in ast.walk(tree):
        if id(n) in skip:
            continue
        if isinstance(n, ast.Call) and isinstance(n.func, ast.Name) and n.func.id in ("tapir", "tapir_on", "tapir_renamed"):
            arg = n.args[1 if n.func.id == "tapir_on" else 0]
            names = [text(x) for x in arg.elts] if n.func.id == "tapir_renamed" and isinstance(arg, ast.Tuple) else [text(arg)]
            if None in names:
                unread.append(n.lineno)
            else:
                used.setdefault(names[0], []).extend(names[1:])
        elif isinstance(n, ast.Dict):
            for key, value in zip(n.keys, n.values):
                if key is not None and text(key) in ("command", "commandName") and text(value) and not text(value).startswith("API."):
                    used.setdefault(text(value), [])
    return used, unread


def main():
    with open(os.path.join(ROOT, "tests", "tapir_commands.json"), encoding="utf-8") as f:
        versions = {v: set(names) for v, names in json.load(f)["versions"].items()}
    with open(BRIDGE, encoding="utf-8") as f:
        used, unread = commands(f.read())
    order = sorted(versions, key=lambda v: [int(x) for x in v.split(".")])

    check("the test sees the bridge's commands ({})".format(len(used)), len(used) >= 17 and "ExecuteCommands" in used and "GetStories" in used, sorted(used))
    check("every Tapir call names its command in the code", not unread, "lines {}".format(unread))
    for v in order:
        if order.index(v) >= order.index(OLDEST):
            missing = sorted(set(used) - versions[v])
            check("Tapir {}: knows every command the bridge uses".format(v), not missing, missing)
    for name, older in sorted(used.items()):
        for old in older:
            has = [v for v in order if old in versions[v]]
            check("{}: the older name {} is a real one ({})".format(name, old, ", ".join(has)), has)

    bad, _ = commands('def t_x(args):\n    return tapir("GetStoryInfo")\n')
    check("the 1.3.1 bug (GetStoryInfo only) would fail here", set(bad) - versions[order[-1]] == {"GetStoryInfo"}, bad)
    print("\n{} failure(s)".format(len(failed)))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
