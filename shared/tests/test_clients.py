"""register_mcp.py: Cline, OpenCode, Kiro, Amazon Q and LM Studio (test_register.py has the other nine), against a fake home.

    python -I tests/test_clients.py
"""
import json
import os
import shutil
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCRIPT = os.path.join(ROOT, "scripts", "register_mcp.py")
with open(os.path.join(ROOT, "bridge", "t3lab-host.json"), encoding="utf-8") as f:
    HOST = json.load(f)
NAME = HOST["mcp"]["serverName"]
BRIDGE = "C:/Users/u/AppData/Roaming/{}/bridge.py".format(HOST["dataDir"])
PY = sys.executable
failed = 0


def check(label, ok, detail=""):
    global failed
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> " + str(detail)[:400]))
    failed += 0 if ok else 1


def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write(data if isinstance(data, str) else json.dumps(data))


def read(path):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def main():
    t = tempfile.mkdtemp(prefix="t3lab_clients_")
    home, appdata, moved = os.path.join(t, "home"), os.path.join(t, "appdata"), os.path.join(t, "models", "lmstudio")
    files = {
        "cline": os.path.join(appdata, "Code", "User", "globalStorage", "saoudrizwan.claude-dev", "settings", "cline_mcp_settings.json"),
        "opencode": os.path.join(home, ".config", "opencode", "opencode.json"),
        "kiro": os.path.join(home, ".kiro", "settings", "mcp.json"),
        "amazon-q": os.path.join(home, ".aws", "amazonq", "mcp.json"),
        "lm-studio": os.path.join(moved, "mcp.json"),
    }
    env = {"HOME": home, "USERPROFILE": home, "APPDATA": appdata, "LOCALAPPDATA": os.path.join(t, "local"), "PATH": t}
    if os.environ.get("SYSTEMROOT"):
        env["SYSTEMROOT"] = os.environ["SYSTEMROOT"]

    def run(*args):
        r = subprocess.run([PY, "-I", SCRIPT] + list(args), capture_output=True, text=True, env=env, timeout=120)
        try:
            return r.returncode, {x["client"]: x for x in json.loads(r.stdout.strip().splitlines()[-1])["results"]}
        except (ValueError, IndexError):
            return r.returncode, r.stdout + r.stderr
    try:
        os.makedirs(home)
        reg = ("--bridge", BRIDGE, "--python", PY)
        code, got = run(*reg)
        check("an empty PC: no app, nothing written", code == 0 and got == {} and os.listdir(home) == [], got)

        write(os.path.join(home, ".lmstudio-home-pointer"), moved + "\n")
        for key in ("cline", "kiro", "amazon-q", "lm-studio"):
            write(files[key], {"mcpServers": {"other": {"command": "x"}}, "keep": 1})
        write(files["opencode"], '{\n  // my settings\n  "theme": "dark",\n  "mcp": {"other": {"type": "remote", "url": "https://x"}},\n}\n')
        code, got = run(*reg)
        for key in files:
            check(key + ": registered and read back", isinstance(got, dict) and got.get(key, {}).get("state") == "connected"
                  and os.path.normcase(got[key]["path"]) == os.path.normcase(files[key]), got)
        for key in ("cline", "kiro", "amazon-q", "lm-studio"):
            d = read(files[key])
            check(key + ": our entry, the other server and settings kept", d["mcpServers"][NAME] == {"command": PY, "args": ["-I", BRIDGE]}
                  and d["mcpServers"]["other"] == {"command": "x"} and d["keep"] == 1, d)
        d = read(files["opencode"])
        check("opencode: its own shape, the rest kept", d["mcp"][NAME] == {"type": "local", "enabled": True, "command": [PY, "-I", BRIDGE]}
              and d["mcp"]["other"]["type"] == "remote" and d["theme"] == "dark", d)

        # the user's own additions stay, an old bridge path is seen and put right
        d["mcp"][NAME].update(enabled=False, environment={"A": "1"}, command=[PY, "-I", "C:/old/bridge.py", "--tier=read"])
        write(files["opencode"], d)
        code, got = run("--check", "--json", "--clients=opencode", *reg)
        check("opencode: an old bridge path is stale", got["opencode"]["status"] == "stale"
              and got["opencode"]["wanted"]["command"] == [PY, "-I", BRIDGE, "--tier=read"], got)
        run("--clients=opencode", *reg)
        e = read(files["opencode"])["mcp"][NAME]
        check("opencode: options, environment and the off switch kept", e == {
            "type": "local", "enabled": False, "environment": {"A": "1"}, "command": [PY, "-I", BRIDGE, "--tier=read"]}, e)
        code, got = run(*reg)
        check("a second run changes nothing", code == 0 and all(r["status"] == "unchanged" for r in got.values()), got)
        code, got = run("--remove")
        left = [k for k, p in files.items() if NAME in json.dumps(read(p))]
        check("remove: gone from every app, others kept", code == 0 and not left and
              all("other" in json.dumps(read(p)) for p in files.values()), (left, got))
    finally:
        shutil.rmtree(t, ignore_errors=True)
    print("\n{} failure(s)".format(failed))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
