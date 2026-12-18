"""register_mcp.py against a fake home: register, idempotent re-run, check, remove; other entries kept;
--check --json, verify after write, stale entries, the user's args kept, Codex in place, JSONC, needs_quit;
the old name t3lab-autocad replaced only where it runs our bridge.

    python -I tests/test_register.py
"""
import json
import os
import subprocess
import sys
import tempfile
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCRIPT = os.path.join(ROOT, "scripts", "register_mcp.py")
failed = 0


def check(label, ok, detail=""):
    global failed
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> " + str(detail)[:300]))
    failed += 0 if ok else 1


def run(env, *args):
    r = subprocess.run([sys.executable, "-I", SCRIPT] + list(args), capture_output=True, text=True, env=env)
    last = r.stdout.strip().splitlines()[-1] if r.stdout.strip() else "{}"
    return r.returncode, json.loads(last)


def main():
    t = tempfile.mkdtemp(prefix="t3labcad_reg_")
    home, appdata = os.path.join(t, "home"), os.path.join(t, "appdata")
    for d in (os.path.join(home, ".cursor"), os.path.join(home, ".codex"), os.path.join(appdata, "Claude"), os.path.join(appdata, "Code", "User")):
        os.makedirs(d)
    with open(os.path.join(home, ".codex", "config.toml"), "w") as f:
        f.write('[model]\nname = "x"\n\n[mcp_servers.t3lab-autocad]\ncommand = "py"\nargs = ["-I", "C:/Users/u/AppData/Roaming/T3LabCAD/bridge.py"]\n'
                '\n[mcp_servers.other]\ncommand = "a"\n')
    with open(os.path.join(appdata, "Claude", "claude_desktop_config.json"), "w") as f:
        json.dump({"mcpServers": {"t3lab-revit": {"command": "py"},
                                  "t3lab-autocad": {"command": "py", "args": ["-I", "C:\\Users\\u\\AppData\\Roaming\\T3LabCAD\\bridge.py"]}},
                   "theme": "dark"}, f)
    with open(os.path.join(home, ".cursor", "mcp.json"), "w") as f:      # same old name, someone else's server: kept
        json.dump({"mcpServers": {"t3lab-autocad": {"command": "node", "args": ["their-server.js"]}}}, f)
    # no claude CLI on PATH, so Claude Code is skipped (not found) in "all" mode
    env = {"HOME": home, "USERPROFILE": home, "APPDATA": appdata, "LOCALAPPDATA": os.path.join(t, "local"), "PATH": os.path.dirname(sys.executable)}
    args = ["--bridge", "C:\\Users\\u\\AppData\\Roaming\\T3LabCAD\\bridge.py", "--python", "C:\\Py\\python.exe"]

    code, out = run(env, *args)
    got = {r["client"]: r["status"] for r in out["results"]}
    check("register: exit 0", code == 0, out)
    check("register: 4 clients", got == {"claude-desktop": "registered", "codex": "registered", "cursor": "registered", "vscode": "registered"}, got)
    claude = json.load(open(os.path.join(appdata, "Claude", "claude_desktop_config.json")))
    check("claude: other server + settings kept", "t3lab-revit" in claude["mcpServers"] and claude["theme"] == "dark", claude)
    check("claude: entry", claude["mcpServers"]["t3lab-cad-mcp"] == {"command": "C:\\Py\\python.exe", "args": ["-I", "C:/Users/u/AppData/Roaming/T3LabCAD/bridge.py"]}, claude)
    vs = json.load(open(os.path.join(appdata, "Code", "User", "mcp.json")))
    check("vscode: servers + type stdio", vs["servers"]["t3lab-cad-mcp"]["type"] == "stdio", vs)
    toml = open(os.path.join(home, ".codex", "config.toml")).read()
    check("codex: table added, others kept", "[mcp_servers.t3lab-cad-mcp]" in toml and "[mcp_servers.other]" in toml and 'name = "x"' in toml, toml)
    check("old name t3lab-autocad replaced where it runs our bridge", "t3lab-autocad" not in claude["mcpServers"]
          and "[mcp_servers.t3lab-autocad]" not in toml and "T3LabCAD/bridge.py\"]\n\n" not in toml, (claude, toml))
    cursor = json.load(open(os.path.join(home, ".cursor", "mcp.json")))
    check("old name kept where it is someone else's server", cursor["mcpServers"]["t3lab-autocad"]["command"] == "node"
          and "t3lab-cad-mcp" in cursor["mcpServers"], cursor)
    check("backups written", any(n.startswith("config.toml.bak-") for n in os.listdir(os.path.join(home, ".codex"))))

    code, out = run(env, *args)
    check("re-run: all unchanged", all(r["status"] == "unchanged" for r in out["results"]), out)
    code, out = run(env, "--check")
    check("check: all registered", len(out["results"]) == 4 and all(r["status"] == "registered" for r in out["results"]), out)
    code, out = run(env, "--remove")
    check("remove: all removed", all(r["status"] == "removed" for r in out["results"]), out)
    toml = open(os.path.join(home, ".codex", "config.toml")).read()
    check("codex: only ours removed", "t3lab-cad-mcp" not in toml and "[mcp_servers.other]" in toml, toml)
    claude = json.load(open(os.path.join(appdata, "Claude", "claude_desktop_config.json")))
    check("claude: only ours removed", "t3lab-cad-mcp" not in claude["mcpServers"] and "t3lab-revit" in claude["mcpServers"], claude)

    shared_tests()

    print("\n{} failure(s)".format(failed))
    sys.exit(1 if failed else 0)


# --------------------------------------------------------------------------- shared by the five T3Lab MCP repos (same text)
# Connect as the MCP Connection window uses it: --check --json, verify after write, stale entries, the user's own args kept,
# Codex written once and in place whatever the header looks like, JSONC, Claude Desktop running, one client failing alone.

def shared_tests():
    import glob
    import re
    import shutil
    import stat
    source = open(SCRIPT, encoding="utf-8").read()
    name = re.search(r'^NAME = "([^"]+)"', source, re.M).group(1)
    folder = re.search(r'"(t3lab[a-z]+)"', source.split("OURS = ", 1)[1]).group(1)
    folder = {"t3labcad": "T3LabCAD"}.get(folder, "T3Lab" + folder[5:].capitalize()).replace("Sketchup", "SketchUp")
    bridge = "C:/Users/u/AppData/Roaming/{}/bridge.py".format(folder)
    py = sys.executable                                           # a Python that exists: never "gone"

    def home_env(*dirs, **extra):
        t = tempfile.mkdtemp(prefix="t3lab_reg2_")
        home, appdata = os.path.join(t, "home"), os.path.join(t, "appdata")
        for d in dirs:
            os.makedirs(os.path.join(t, d))
        os.makedirs(home, exist_ok=True)
        env = {"HOME": home, "USERPROFILE": home, "APPDATA": appdata, "LOCALAPPDATA": os.path.join(t, "local"),
               "PATH": os.path.dirname(sys.executable), "T3LAB_CLAUDE_DESKTOP_RUNNING": "0"}
        env.update(extra)
        return t, home, appdata, env

    def write(path, text):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)

    def by_client(out):
        return {r["client"]: r for r in out.get("results", [])}

    reg = ["--bridge", bridge, "--python", py]

    # --check --json: every client, stale and connected told apart (Codex compared too)
    t, home, appdata, env = home_env("home/.cursor", "home/.codex")
    write(os.path.join(home, ".cursor", "mcp.json"), json.dumps({"mcpServers": {name: {"command": py, "args": ["-I", "C:/old/bridge.py"]}}}))
    write(os.path.join(home, ".codex", "config.toml"), '[mcp_servers.{}]\ncommand = "{}"\nargs = ["-I", "C:/old/bridge.py"]\n'.format(
        name, py.replace("\\", "\\\\")))
    code, out = run(env, "--check", "--json", *reg)
    got = by_client(out)
    check("check --json: every known client, also the ones not on this PC", len(got) == 9 and got["windsurf"]["status"] == "not_found"
          and got["windsurf"]["found"] is False, got.keys())
    check("check --json: an old bridge path is stale, not registered", got["cursor"]["status"] == "stale" and
          "old bridge" in got["cursor"]["reason"] and got["cursor"]["wanted"]["args"][1] == bridge, got["cursor"])
    check("check --json: Codex compared too (stale)", got["codex"]["status"] == "stale", got["codex"])
    check("check --json: fields", all(k in got["cursor"] for k in ("client", "label", "found", "status", "path", "current", "wanted", "reason")))
    code, out = run(env, "--clients=cursor,codex", *reg)
    got = by_client(out)
    check("update: state connected after reading the file again", code == 0 and got["cursor"]["state"] == "connected"
          and got["codex"]["state"] == "connected", out)
    code, out = run(env, "--check", "--json", "--clients", "cursor,codex", *reg)
    check("check --json after the update: connected", all(r["status"] == "connected" for r in out["results"]), out)

    # the user's own options kept: args after the bridge path, env, other fields; JSON and TOML
    t, home, appdata, env = home_env("home/.cursor", "home/.codex")
    write(os.path.join(home, ".cursor", "mcp.json"), json.dumps({"mcpServers": {name: {
        "command": "python", "args": ["-I", "C:/old/bridge.py", "--tier=read", "--deny=a,b"], "env": {"X": "1"}, "disabled": False}}}))
    write(os.path.join(home, ".codex", "config.toml"),
          '# mine\n[mcp_servers.{0}]\ncommand = "python"\nargs = [\n  "-I",\n  "C:/old/bridge.py",  # old\n  "--tier=read",\n]\n'
          'tool_timeout_sec = 120\n\n[mcp_servers.{0}.env]\nX = "1"\n\n[other]\nk = 1\n'.format(name))
    code, out = run(env, "--clients", "cursor,codex", *reg)
    e = json.load(open(os.path.join(home, ".cursor", "mcp.json")))["mcpServers"][name]
    check("update keeps --tier / --deny, env and other fields (JSON)", e["args"] == ["-I", bridge, "--tier=read", "--deny=a,b"]
          and e["env"] == {"X": "1"} and e["disabled"] is False and e["command"] == py, e)
    toml = open(os.path.join(home, ".codex", "config.toml")).read()
    check("update keeps args, timeouts, env and comments (Codex)", '"--tier=read"' in toml and "tool_timeout_sec = 120" in toml and
          "[mcp_servers.{}.env]".format(name) in toml and 'X = "1"' in toml and "# mine" in toml and "[other]" in toml
          and "C:/old" not in toml and toml.count("[mcp_servers.{}]".format(name)) == 1, toml)

    # Codex: written once (no rewrite, no new backup) and the header however spelled (no second table)
    t, home, appdata, env = home_env("home/.codex")
    path = os.path.join(home, ".codex", "config.toml")
    run(env, "--clients", "codex", *reg)
    before, mtime = open(path).read(), os.path.getmtime(path)
    time.sleep(1.1)
    code, out = run(env, "--clients", "codex", *reg)
    check("Codex: a second run is unchanged and does not touch the file", out["results"][0]["status"] == "unchanged" and
          open(path).read() == before and os.path.getmtime(path) == mtime, out)
    for header in ('[mcp_servers."{}"]', "[ mcp_servers . '{}' ]", "[mcp_servers.{}] # T3Lab"):
        write(path, '[x]\na = 1\n\n{}\ncommand = "py"\nargs = ["-I", "C:/old/bridge.py"]\n'.format(header.format(name)))
        code, out = run(env, "--clients", "codex", *reg)
        toml = open(path).read()
        check("Codex header {}: updated in place, one table".format(header.format("<name>")), out["results"][0]["state"] == "connected"
              and len(re.findall(r"^\s*\[\s*mcp_servers", toml, re.M)) == 1 and bridge in toml, toml)
    write(path, '[mcp_servers.{0}]\ncommand = "py"\nargs = ["-I", "C:/old/bridge.py"]\n\n[mcp_servers."{0}"]\ncommand = "py2"\n'.format(name))
    run(env, "--clients", "codex", *reg)
    toml = open(path).read()
    check("Codex: a duplicate table (another header spelling) is folded into one", len(re.findall(r"^\[mcp_servers", toml, re.M)) == 1, toml)
    write(path, '[mcp_servers]\n{} = {{ command = "py", args = ["-I", "C:/old/bridge.py", "--tier=read"], env = {{ X = "1" }} }}\nother = {{ command = "a" }}\n'.format(name))
    code, out = run(env, "--clients", "codex", *reg)
    toml = open(path).read()
    check("Codex: an inline entry becomes our table, its args and env kept", out["results"][0]["state"] == "connected" and
          'other = { command = "a" }' in toml and '"--tier=read"' in toml and 'X = "1"' in toml and "C:/old" not in toml, toml)
    run(env, "--remove", "--clients", "codex", *reg)
    check("Codex: remove leaves the others", name not in open(path).read() and "other" in open(path).read(), open(path).read())

    # JSONC (VS Code, Cursor): comments and trailing commas read; the backup keeps them
    t, home, appdata, env = home_env("home/.cursor")
    path = os.path.join(home, ".cursor", "mcp.json")
    write(path, '{\n  // mine\n  "mcpServers": {\n    "keep": {"command": "x", "args": ["a//b", "/*c*/"],}, /* x */\n  },\n}\n')
    code, out = run(env, "--clients", "cursor", *reg)
    data = json.load(open(path))
    backups = glob.glob(path + ".bak-*")
    check("JSONC: read, ours added, others kept as they were", out["results"][0]["state"] == "connected" and
          data["mcpServers"]["keep"]["args"] == ["a//b", "/*c*/"] and name in data["mcpServers"], (out, data))
    check("JSONC: the backup keeps the comments", backups and "// mine" in open(backups[0]).read())
    write(path, '{ "mcpServers": { oops } }')
    code, out = run(env, "--clients", "cursor", *reg)
    check("not JSON at all: refused with a reason, file untouched", code == 1 and out["results"][0]["state"] == "error"
          and "not valid JSON" in out["results"][0]["detail"] and "oops" in open(path).read(), out)

    # one client failing does not stop the others (exit 1)
    t, home, appdata, env = home_env("home/.cursor", "home/.gemini", "home/.codeium/windsurf")
    write(os.path.join(home, ".gemini", "settings.json"), "{ not json")
    code, out = run(env, *reg)
    got = by_client(out)
    check("one client fails, the others are still written", code == 1 and got["gemini"]["status"] == "fail" and
          got["cursor"]["state"] == "connected" and got["windsurf"]["state"] == "connected", out)

    # Claude Desktop running: needs_quit (not silently skipped); an entry already right needs no quitting
    t, home, appdata, env = home_env("appdata/Claude", T3LAB_CLAUDE_DESKTOP_RUNNING="1")
    code, out = run(env, "--clients", "claude-desktop", *reg)
    check("Claude Desktop running: skipped, state needs_quit, exit 3", code == 3 and out["results"][0]["state"] == "needs_quit", out)
    code, out = run(env, "--check", "--json", "--clients", "claude-desktop", *reg)
    check("check --json: needs_quit while Claude Desktop runs", out["results"][0]["status"] == "needs_quit", out)
    env["T3LAB_CLAUDE_DESKTOP_RUNNING"] = "0"
    run(env, "--clients", "claude-desktop", *reg)
    env["T3LAB_CLAUDE_DESKTOP_RUNNING"] = "1"
    code, out = run(env, "--clients", "claude-desktop", *reg)
    check("Claude Desktop running, entry already right: unchanged, exit 0", code == 0 and out["results"][0]["status"] == "unchanged", out)

    # Claude Code through its CLI: unchanged when right (no remove + add every time), found without ~/.claude.json
    t, home, appdata, env = home_env("bin")
    fake = os.path.join(t, "bin", "claude")
    write(fake, "#!{}\nimport json, os, sys\np = os.path.join(os.path.expanduser('~'), '.claude.json')\n"
                "d = json.load(open(p)) if os.path.exists(p) else {{}}\ns = d.setdefault('mcpServers', {{}})\na = sys.argv[1:]\n"
                "open(p + '.calls', 'a').write(' '.join(a[:2]) + '\\n')\n"
                "if a[:2] == ['mcp', 'remove']: s.pop(a[-1], None)\n"
                "elif a[:2] == ['mcp', 'add-json']: s[a[-2]] = json.loads(a[-1])\n"
                "json.dump(d, open(p, 'w'))\n".format(sys.executable))
    os.chmod(fake, os.stat(fake).st_mode | stat.S_IEXEC)
    env["PATH"] = os.path.join(t, "bin") + os.pathsep + env["PATH"]
    if os.name != "nt":
        code, out = run(env, "--clients", "claude-code", *reg)
        check("Claude Code: CLI on PATH, no ~/.claude.json yet: registered (not not_found) and checked",
              out["results"][0]["status"] == "registered" and out["results"][0]["state"] == "connected", out)
        code, out = run(env, "--clients", "claude-code", *reg)
        calls = open(os.path.join(home, ".claude.json.calls")).read().split("\n")
        check("Claude Code: a second run is unchanged, the CLI not called again", out["results"][0]["status"] == "unchanged"
              and len([c for c in calls if c]) == 1, (out, calls))

    # VS Code named with no folder yet, Antigravity's own folder first
    t, home, appdata, env = home_env("home/.gemini/antigravity-ide", "home/.gemini/antigravity")
    code, out = run(env, "--clients", "vscode,antigravity", *reg)
    got = by_client(out)
    check("VS Code named, no folder yet: one row, file made", got.get("vscode", {}).get("state") == "connected", out)
    check("Antigravity: ~/.gemini/antigravity preferred", got["antigravity"]["path"] == os.path.join(home, ".gemini", "antigravity", "mcp_config.json"), got)

    # backups: the newest 3 kept; a symlinked config stays a symlink
    t, home, appdata, env = home_env("home/.cursor", "real")
    real = os.path.join(t, "real", "mcp.json")
    write(real, "{}")
    link = os.path.join(home, ".cursor", "mcp.json")
    if os.name != "nt":
        os.symlink(real, link)
        for i in range(5):
            write(real, json.dumps({"mcpServers": {"n{}".format(i): {"command": "x"}}}))
            run(env, "--clients", "cursor", *reg)
            time.sleep(1.05)
        check("backups: the newest 3 kept", len(glob.glob(real + ".bak-*")) == 3, os.listdir(os.path.dirname(real)))
        check("a symlinked config: the link kept, the file it points to written", os.path.islink(link) and name in open(real).read())
        check("no temporary file left", not [n for n in os.listdir(os.path.dirname(real)) if n.endswith(".tmp")])

    # the bridge's connect: its own --check (not the bridge status), --clients with a space, --dry-run and --json passed on
    bridges = glob.glob(os.path.join(ROOT, "bridge", "t3lab_*_bridge.py"))
    t, home, appdata, env = home_env("home/.cursor")
    r = subprocess.run([sys.executable, "-I", bridges[0], "connect", "--check", "--json", "--clients", "cursor"], capture_output=True,
                       text=True, env=env, timeout=60)
    last = (r.stdout.strip().splitlines() or ["{}"])[-1]
    check("bridge connect --check --json --clients cursor: register_mcp's check, not the bridge status",
          json.loads(last).get("mode") == "check" and [x["client"] for x in json.loads(last)["results"]] == ["cursor"], r.stdout[-300:])
    r = subprocess.run([sys.executable, "-I", bridges[0], "connect", "--dry-run", "--clients=cursor"], capture_output=True, text=True,
                       env=env, timeout=60)
    check("bridge connect --dry-run: passed on, nothing written", "would_register" in r.stdout and
          not os.path.exists(os.path.join(home, ".cursor", "mcp.json")), r.stdout[-300:])

    # a timeout ends the grandchildren too
    if os.name != "nt":
        sys.path.insert(0, os.path.dirname(SCRIPT))
        import register_mcp
        pidfile = os.path.join(t, "pid")
        try:
            register_mcp.run_tree(["sh", "-c", "sleep 60 & echo $! > {}; wait".format(pidfile)], 1)
        except subprocess.TimeoutExpired:
            pass
        time.sleep(0.3)
        pid = int(open(pidfile).read())
        alive = os.path.exists("/proc/{}".format(pid)) and "Z" not in open("/proc/{}/stat".format(pid)).read().split()[2:3]
        check("run_tree: a timeout ends the grandchild too", not alive)
    shutil.rmtree(t, ignore_errors=True)


if __name__ == "__main__":
    main()
