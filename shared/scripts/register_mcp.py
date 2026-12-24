"""Add (or update / remove / check) this T3Lab MCP server (t3lab-revit-mcp, t3lab-cad-mcp, ...) in every MCP client found on this PC.

    python -I register_mcp.py --bridge <bridge.py> --python <python.exe> [--clients all|a,b] [--check [--json]] [--remove] [--dry-run] [--force]

Clients: claude-desktop, claude-code, codex, cursor, vscode, copilot, gemini, antigravity, windsurf, cline, opencode, kiro,
amazon-q, lm-studio (the same 14 apps as T3Lab Harness).
"all" (default) = every client whose config folder or CLI exists; a client named explicitly is written even if not found.
Each config file is backed up (<file>.bak-<time>, the newest 3 kept) before the first change; other servers and settings
are kept, and so are the user's own additions to our entry: options after the bridge path (--tier=read, --deny=...), env and
other fields. JSON with comments or trailing commas (JSONC) is read and written back as plain JSON (the backup keeps the comments).
Claude Desktop rewrites its config when it quits, so it is not written while it runs (status skipped, state needs_quit, exit 3)
unless --force; an entry that is already right needs no write and no quitting.
After a write the file is read again: "state" says what is there now (connected = the entry this run wanted).
--check compares each entry with the one this run would write and changes nothing: connected, stale (an old bridge path, a
Python that is gone, no -I), not_connected. With --json it prints only one JSON line, every known client:
    {"results": [{client, label, found, status, path, current, wanted, reason, files}]}
    status: connected | stale | not_connected | not_found | needs_quit | error

The last stdout line is one JSON object (for installers and AI agents): {"results": [{client, status, path, detail, state, reason}]}.
Exit: 0 done, 1 a client failed (the others still ran), 2 wrong arguments, 3 Claude Desktop is running.
One file for all five T3Lab MCPs: t3lab-host.json next to it (installed) or in ../bridge (a staged tree) says which server.
Standard library only, Python 3.8+.
"""

import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time

# server name -> (earlier names, texts that mark our bridge). Register / remove also drop an entry under an earlier name, but
# only when it runs our bridge, never a server of someone else that happens to share the name.
SERVERS = {
    "t3lab-revit-mcp": ((), ("t3labrevit", "t3lab_revit_bridge")),
    "t3lab-cad-mcp": (("t3lab-autocad",), ("t3labcad", "t3lab_cad_bridge")),            # renamed 2026-11-27
    "t3lab-sketchup-mcp": ((), ("t3labsketchup", "t3lab_sketchup_bridge")),
    "t3lab-archicad-mcp": ((), ("t3labarchicad", "t3lab_archicad_bridge")),
    "t3lab-tekla-mcp": ((), ("t3labtekla", "t3lab_tekla_bridge")),
}


def own_server():
    """mcp.serverName of the host descriptor that ships with this copy."""
    here = os.path.dirname(os.path.abspath(__file__))
    for path in (os.path.join(here, "t3lab-host.json"), os.path.join(here, "..", "bridge", "t3lab-host.json")):
        try:
            with open(path, encoding="utf-8-sig") as f:
                name = json.load(f)["mcp"]["serverName"]
            if name in SERVERS:
                return name
        except (OSError, ValueError, KeyError, TypeError):
            continue
    sys.exit("t3lab-host.json is not next to register_mcp.py: install again (README).")


NAME = own_server()
LEGACY, OURS = SERVERS[NAME]
CLAUDE_RUNNING = 3
BACKUPS_KEPT = 3
HOME = os.path.expanduser("~")
APPDATA = os.environ.get("APPDATA") or os.path.join(HOME, "AppData", "Roaming")
LOCALAPPDATA = os.environ.get("LOCALAPPDATA") or os.path.join(HOME, "AppData", "Local")
MAC = sys.platform == "darwin"
MAC_SUPPORT = os.path.join(HOME, "Library", "Application Support")
XDG_CONFIG = os.environ.get("XDG_CONFIG_HOME") or os.path.join(HOME, ".config")
NO_WINDOW = 0x08000000 if os.name == "nt" else 0          # CREATE_NO_WINDOW
NEW_GROUP = 0x00000200 if os.name == "nt" else 0          # CREATE_NEW_PROCESS_GROUP


# --------------------------------------------------------------------------- where each client keeps its config

def claude_desktop_paths():
    if MAC:
        return [os.path.join(MAC_SUPPORT, "Claude", "claude_desktop_config.json")]
    paths = [os.path.join(APPDATA, "Claude", "claude_desktop_config.json")]
    packages = os.path.join(LOCALAPPDATA, "Packages")
    try:
        for name in os.listdir(packages):     # Microsoft Store (MSIX) build keeps a private copy of %APPDATA%
            if name.lower().startswith("claude_") or name.lower().startswith("anthropic"):
                paths.append(os.path.join(packages, name, "LocalCache", "Roaming", "Claude", "claude_desktop_config.json"))
    except OSError:
        pass
    return paths


def claude_desktop_found():
    return any(os.path.isdir(os.path.dirname(p)) for p in claude_desktop_paths()) or \
        os.path.isdir(os.path.join(LOCALAPPDATA, "AnthropicClaude")) or (MAC and os.path.isdir("/Applications/Claude.app"))


def claude_desktop_targets():
    paths = claude_desktop_paths()
    return [p for p in paths if os.path.isdir(os.path.dirname(p))] or paths[:1]


def claude_code_path():
    return os.path.join(HOME, ".claude.json")


def claude_code_found():
    return bool(which("claude")) or os.path.isfile(claude_code_path()) or os.path.isdir(os.path.join(HOME, ".claude"))


def codex_path():
    home = os.environ.get("CODEX_HOME") or os.path.join(HOME, ".codex")
    return os.path.join(home, "config.toml")


def codex_found():
    return os.path.isdir(os.path.dirname(codex_path())) or bool(which("codex"))


ANTIGRAVITY = (                       # Antigravity's own folder first; the other two are older builds / forks
    os.path.join(HOME, ".gemini", "antigravity"),
    os.path.join(HOME, ".gemini", "antigravity-ide"),
    os.path.join(HOME, ".antigravity"),
)


def antigravity_path():
    for folder in ANTIGRAVITY:                       # an existing config wins, in this order
        if os.path.isfile(os.path.join(folder, "mcp_config.json")):
            return os.path.join(folder, "mcp_config.json")
    for folder in ANTIGRAVITY:                       # else the first folder that exists
        if os.path.isdir(folder):
            return os.path.join(folder, "mcp_config.json")
    return os.path.join(ANTIGRAVITY[0], "mcp_config.json")


def antigravity_found():
    return any(os.path.isdir(f) for f in ANTIGRAVITY) or os.path.isdir(os.path.join(LOCALAPPDATA, "Programs", "Antigravity")) or \
        (MAC and os.path.isdir("/Applications/Antigravity.app"))


def vscode_user_dirs():
    bases = [APPDATA] if os.name == "nt" or os.environ.get("APPDATA") else []
    bases += [MAC_SUPPORT] if MAC else [] if os.name == "nt" else [XDG_CONFIG]
    return [os.path.join(base, edition, "User") for base in bases for edition in ("Code", "Code - Insiders")]


def vscode_paths():
    found = [os.path.join(u, "mcp.json") for u in vscode_user_dirs() if os.path.isdir(u)]
    return found or [os.path.join(vscode_user_dirs()[0], "mcp.json")]     # named explicitly with no folder yet: VS Code's own


def vscode_found():
    return any(os.path.isdir(u) for u in vscode_user_dirs()) or bool(which("code"))


def copilot_home():
    return os.environ.get("COPILOT_HOME") or os.path.join(HOME, ".copilot")


def cline_dirs():
    """Cline's own folder in each VS Code edition."""
    return [os.path.join(u, "globalStorage", "saoudrizwan.claude-dev") for u in vscode_user_dirs()]


def cline_paths():
    dirs = [d for d in cline_dirs() if os.path.isdir(d)] or cline_dirs()[:1]
    return [os.path.join(d, "settings", "cline_mcp_settings.json") for d in dirs]


def opencode_dir():
    return os.path.join(XDG_CONFIG, "opencode")                  # ~/.config/opencode on Windows too


def lm_studio_home():
    """~/.lmstudio, or the folder the user moved it to (LM Studio writes that path into ~/.lmstudio-home-pointer)."""
    try:
        moved = read_text(os.path.join(HOME, ".lmstudio-home-pointer")).strip()
        if os.path.isabs(moved):
            return moved
    except (OSError, ValueError):
        pass
    return os.path.join(HOME, ".lmstudio")


def which(name):
    return shutil.which(name)


# key -> label, kind, paths(), found(), top-level key, fields our entry needs (added when missing)
CLIENTS = [
    ("claude-desktop", "Claude Desktop", "json", claude_desktop_targets, claude_desktop_found, "mcpServers", {}),
    ("claude-code", "Claude Code", "claude-code", lambda: [claude_code_path()], claude_code_found, "mcpServers", {"type": "stdio"}),
    ("codex", "Codex (ChatGPT)", "toml", lambda: [codex_path()], codex_found, None, {}),
    ("cursor", "Cursor", "json", lambda: [os.path.join(HOME, ".cursor", "mcp.json")],
     lambda: os.path.isdir(os.path.join(HOME, ".cursor")), "mcpServers", {}),
    ("vscode", "VS Code (Copilot)", "json", vscode_paths, vscode_found, "servers", {"type": "stdio"}),
    ("copilot", "GitHub Copilot CLI", "json", lambda: [os.path.join(copilot_home(), "mcp-config.json")],
     lambda: os.path.isdir(copilot_home()), "mcpServers", {"type": "stdio", "tools": ["*"]}),
    ("gemini", "Gemini CLI", "json", lambda: [os.path.join(HOME, ".gemini", "settings.json")],
     lambda: os.path.isfile(os.path.join(HOME, ".gemini", "settings.json")) or bool(which("gemini")), "mcpServers", {}),
    ("antigravity", "Antigravity", "json", lambda: [antigravity_path()], antigravity_found, "mcpServers", {}),
    ("windsurf", "Windsurf", "json", lambda: [os.path.join(HOME, ".codeium", "windsurf", "mcp_config.json")],
     lambda: os.path.isdir(os.path.join(HOME, ".codeium", "windsurf")), "mcpServers", {}),
    ("cline", "Cline", "json", cline_paths, lambda: any(os.path.isdir(d) for d in cline_dirs()), "mcpServers", {}),
    ("opencode", "OpenCode", "json", lambda: [os.path.join(opencode_dir(), "opencode.json")],
     lambda: os.path.isdir(opencode_dir()) or bool(which("opencode")), "mcp", {"type": "local", "enabled": True}),
    ("kiro", "Kiro", "json", lambda: [os.path.join(HOME, ".kiro", "settings", "mcp.json")],
     lambda: os.path.isdir(os.path.join(HOME, ".kiro")) or bool(which("kiro")), "mcpServers", {}),
    ("amazon-q", "Amazon Q", "json", lambda: [os.path.join(HOME, ".aws", "amazonq", "mcp.json")],
     lambda: os.path.isdir(os.path.join(HOME, ".aws", "amazonq")), "mcpServers", {}),
    ("lm-studio", "LM Studio", "json", lambda: [os.path.join(lm_studio_home(), "mcp.json")],
     lambda: os.path.isdir(lm_studio_home()), "mcpServers", {}),
]
SPEC = {c[0]: c for c in CLIENTS}
ALL = [c[0] for c in CLIENTS]


class Failed(Exception):
    """One client could not be read or written: a short reason for the user (the other clients still run)."""


# --------------------------------------------------------------------------- processes

def run_tree(cmd, timeout=60):
    """subprocess.run that also ends the grandchildren on a timeout (the claude CLI is node under a .cmd)."""
    kw = dict(stdout=subprocess.PIPE, stderr=subprocess.PIPE, stdin=subprocess.DEVNULL)
    if os.name == "nt":
        kw["creationflags"] = NO_WINDOW | NEW_GROUP
    else:
        kw["start_new_session"] = True
    p = subprocess.Popen(cmd, **kw)
    try:
        out, err = p.communicate(timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_tree(p)
        p.communicate()
        raise
    return subprocess.CompletedProcess(cmd, p.returncode, out.decode("utf-8", "replace"), err.decode("utf-8", "replace"))


def kill_tree(p):
    try:
        if os.name == "nt":
            subprocess.run(["taskkill", "/PID", str(p.pid), "/T", "/F"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                           creationflags=NO_WINDOW, timeout=30)
        else:
            os.killpg(p.pid, signal.SIGKILL)
    except (OSError, subprocess.SubprocessError):
        pass
    try:
        p.kill()
    except OSError:
        pass


def claude_desktop_running():
    forced = os.environ.get("T3LAB_CLAUDE_DESKTOP_RUNNING")      # tests, and installers that already know
    if forced in ("0", "1"):
        return forced == "1"
    try:
        if os.name == "nt":
            out = run_tree(["powershell", "-NoProfile", "-Command", "(Get-Process claude -ErrorAction SilentlyContinue).Path"], 20).stdout
            # Claude Code also ships a claude.exe: only the desktop app's install folders count
            return any(("\\anthropicclaude\\" in line.lower() or "\\windowsapps\\" in line.lower()) for line in out.splitlines())
        if MAC:
            return run_tree(["pgrep", "-f", "/Claude.app/Contents/MacOS/"], 10).returncode == 0
    except (OSError, subprocess.SubprocessError):
        pass
    return False


QUIT_CLAUDE = "Claude Desktop is running and would overwrite the change when it quits: quit it (tray icon > Quit), then run this again"


# --------------------------------------------------------------------------- files

def read_text(path):
    with open(path, "r", encoding="utf-8-sig") as f:      # Notepad / PowerShell 5 write a BOM
        return f.read()


def why(ex, path):
    """An OSError as a short reason: which file, and what to do."""
    name = os.path.basename(path)
    if getattr(ex, "winerror", None) == 32:
        return "{} is open in another app".format(name)
    if isinstance(ex, PermissionError):
        return "no permission to write {}".format(name)
    if isinstance(ex, FileNotFoundError):
        return "the folder of {} is missing".format(name)
    return "{}: {}".format(name, ex.strerror or ex)


def prune_backups(real):
    folder, base = os.path.split(real)
    try:
        olds = sorted(n for n in os.listdir(folder) if n.startswith(base + ".bak-"))
    except OSError:
        return
    for n in olds[:-BACKUPS_KEPT]:
        try:
            os.remove(os.path.join(folder, n))
        except OSError:
            pass


def write_text(path, text, backed_up):
    """Back up (once per run), then replace the file atomically. A symlink is followed: the file it points to changes."""
    real = os.path.realpath(path)
    folder = os.path.dirname(real)
    try:
        os.makedirs(folder, exist_ok=True)
        if os.path.isfile(real) and real not in backed_up:
            stamp = time.strftime("%Y%m%d-%H%M%S")
            backup, n = real + ".bak-" + stamp, 1
            while os.path.exists(backup):
                n += 1
                backup = "{}.bak-{}-{}".format(real, stamp, n)
            shutil.copy2(real, backup)
            backed_up.add(real)
            prune_backups(real)
        fd, tmp = tempfile.mkstemp(prefix=os.path.basename(real) + ".", suffix=".t3lab.tmp", dir=folder)
        try:
            with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as f:
                f.write(text)
            if os.path.isfile(real):
                try:
                    shutil.copymode(real, tmp)
                except OSError:
                    pass
            os.replace(tmp, real)
        except BaseException:
            try:
                os.remove(tmp)
            except OSError:
                pass
            raise
    except OSError as ex:
        raise Failed(why(ex, path))


# --------------------------------------------------------------------------- JSON with comments (JSONC)

def strip_jsonc(text):
    """Comments and trailing commas out, strings untouched."""
    out, i, n = [], 0, len(text)
    while i < n:
        ch = text[i]
        if ch == '"':
            j = i + 1
            while j < n and text[j] != '"':
                j += 2 if text[j] == "\\" else 1
            out.append(text[i:j + 1])
            i = j + 1
        elif text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
        elif ch == ",":
            j = i + 1
            while j < n and text[j] in " \t\r\n":
                j += 1
            if j < n and text[j] in "}]":
                i += 1                                             # a trailing comma
                continue
            if text.startswith("//", j) or text.startswith("/*", j):
                rest = strip_jsonc(text[j:]).lstrip()              # a comma, a comment, then the closing bracket
                if rest[:1] in ("}", "]"):
                    i += 1
                    continue
            out.append(ch)
            i += 1
        else:
            out.append(ch)
            i += 1
    return "".join(out)


def load_json(path):
    """(data, had_comments); {} for a missing or empty file; Failed when it is not JSON even without comments."""
    if not os.path.isfile(path):
        return {}, False
    try:
        raw = read_text(path).strip()
    except OSError as ex:
        raise Failed(why(ex, path))
    if not raw:
        return {}, False
    try:
        return json.loads(raw), False
    except ValueError:
        pass
    try:
        return json.loads(strip_jsonc(raw)), True
    except ValueError as ex:
        raise Failed("{} is not valid JSON (line {})".format(os.path.basename(path), getattr(ex, "lineno", "?")))


# --------------------------------------------------------------------------- our entry

def norm(p):
    p = (p or "").strip().replace("\\", "/") if isinstance(p, str) else ""
    head, rest = p[:2], p[2:]
    while "//" in rest:                                            # keep a leading // (a network share)
        rest = rest.replace("//", "/")
    p = head + rest
    return p.lower() if os.name == "nt" or re.match(r"^[A-Za-z]:/", p) else p


def bridge_index(args):
    for i, a in enumerate(args):
        if isinstance(a, str) and a.lower().endswith(".py"):
            return i
    return -1


def user_tail(old):
    """What the user added after the bridge path (--tier=read, --deny=a ...): kept on every update."""
    args = old.get("args") if isinstance(old, dict) else None
    if not isinstance(args, list):
        return []
    i = bridge_index(args)
    return list(args[i + 1:]) if i >= 0 else []


def python_ok(cmd, wanted):
    if not isinstance(cmd, str) or not cmd.strip():
        return False
    if norm(cmd) == norm(wanted):
        return True
    return os.path.isfile(cmd) or bool(which(cmd))


def judge(cur, python, bridge):
    """(status, reason) of the entry now in a config against the one we would write."""
    if cur is None:
        return "not_connected", ""
    if not isinstance(cur, dict):
        return "stale", "Entry is not a server object"
    if not python and not bridge:
        return "connected", ""                                     # --check with nothing to compare with: present
    args = cur.get("args") if isinstance(cur.get("args"), list) else []
    i = bridge_index(args)
    if bridge and (i < 0 or norm(args[i]) != norm(bridge)):
        return "stale", "Points to an old bridge path"
    if python and not python_ok(cur.get("command"), python):
        return "stale", "Its Python is gone"
    if "-I" not in args[:max(i, 0)]:
        return "stale", "Runs without -I"
    return "connected", ""


OPENCODE = "mcp"                                                  # OpenCode's top-level key


def plain_entry(top, e):
    """OpenCode's {"command": [program, args...], "environment"} as the {"command", "args"} every other app uses."""
    if top != OPENCODE or not isinstance(e, dict) or not isinstance(e.get("command"), list):
        return e
    out = {k: v for k, v in e.items() if k != "command"}
    out["command"], out["args"] = (e["command"] or [""])[0], list(e["command"][1:])
    return out


def app_entry(top, e):
    """The other way round: our entry in the app's own shape."""
    if top != OPENCODE:
        return e
    out = {k: v for k, v in e.items() if k not in ("command", "args")}
    out["command"] = [e["command"]] + list(e["args"])
    return out


def wanted_entry(old, python, bridge, extra):
    """Our entry with the user's own additions kept: other fields, env, options after the bridge path."""
    e = dict(old) if isinstance(old, dict) else {}
    for key in ("url", "httpUrl", "serverUrl"):
        e.pop(key, None)                                           # a remote server of the same name: now ours, stdio
    if e.get("type") not in (None, "stdio"):
        e["type"] = extra.get("type", "stdio")                     # OpenCode calls it "local"
    for k, v in extra.items():
        e.setdefault(k, v)
    e["command"] = python
    e["args"] = ["-I", bridge] + user_tail(old)
    return e


def ours(text):
    text = (text if isinstance(text, str) else json.dumps(text)).lower()
    return any(m in text for m in OURS)


def legacy_json(servers):
    """Old names of this server in a JSON config that still run our bridge."""
    return [n for n in LEGACY if isinstance(servers, dict) and n in servers and ours(servers[n])]


# --------------------------------------------------------------------------- JSON clients

def json_current(path, top):
    data, _ = load_json(path)
    if not isinstance(data, dict):
        raise Failed("{}: unexpected JSON shape".format(os.path.basename(path)))
    servers = data.get(top)
    return plain_entry(top, servers.get(NAME)) if isinstance(servers, dict) else None


def do_json(path, top, python, bridge, extra, mode, dry, backed_up):
    data, comments = load_json(path)
    if not isinstance(data, dict):
        raise Failed("{}: unexpected JSON shape".format(os.path.basename(path)))
    servers = data.get(top)
    old = legacy_json(servers)
    note = "comments removed, the backup keeps them" if comments else ""
    if mode == "remove":
        if not isinstance(servers, dict) or (NAME not in servers and not old):
            return "unchanged", "not registered"
        if dry:
            return "would_remove", ""
        for n in [NAME] + old:
            servers.pop(n, None)
        write_text(path, json.dumps(data, ensure_ascii=False, indent=2) + "\n", backed_up)
        return "removed", note
    if servers is not None and not isinstance(servers, dict):
        raise Failed("{}: \"{}\" is not an object".format(os.path.basename(path), top))
    base = (servers or {}).get(NAME)
    if base is None and old:
        base = servers[old[0]]                                     # the old name's own options move over
    new = app_entry(top, wanted_entry(plain_entry(top, base), python, bridge, extra))
    if isinstance(servers, dict) and servers.get(NAME) == new and not old:
        return "unchanged", "already registered"
    if dry:
        return "would_register", json.dumps(new)
    if not isinstance(servers, dict):
        servers = data[top] = {}
    servers[NAME] = new
    for n in old:
        del servers[n]
    write_text(path, json.dumps(data, ensure_ascii=False, indent=2) + "\n", backed_up)
    return "registered", "; ".join(x for x in (("replaces " + ", ".join(old)) if old else "", note) if x)


# --------------------------------------------------------------------------- Codex (TOML)

KEY = r'(?:"(?:[^"\\]|\\.)*"|\'[^\']*\'|[A-Za-z0-9_-]+)'
KEY_RE = re.compile(r"\s*(" + KEY + r")\s*")


def toml_key_path(text):
    """'mcp_servers . "a-b".env' -> ['mcp_servers', 'a-b', 'env']; None when it is not a dotted key."""
    parts, i, text = [], 0, text.strip()
    while True:
        m = KEY_RE.match(text, i)
        if not m:
            return None
        k = m.group(1)
        if k[0] == '"':
            try:
                k = json.loads(k)
            except ValueError:
                k = k[1:-1]
        elif k[0] == "'":
            k = k[1:-1]
        parts.append(k)
        i = m.end()
        if i >= len(text):
            return parts
        if text[i] != ".":
            return None
        i += 1


def toml_header(line):
    m = re.match(r"^\s*\[(?!\[)(.*?)\]\s*(?:#.*)?$", line)
    return toml_key_path(m.group(1)) if m else None


def toml_parse_value(s, i=0):
    """A string, an array (also over lines), an inline table (as text), a number / bool -> (value, index after it)."""
    n = len(s)

    def skip(i, newlines=True):
        while i < n:
            if s[i] in " \t\r" or (newlines and s[i] == "\n"):
                i += 1
            elif s[i] == "#" and newlines:
                while i < n and s[i] != "\n":
                    i += 1
            else:
                break
        return i
    i = skip(i, False)
    if s.startswith('"""', i) or s.startswith("'''", i):
        q = s[i:i + 3]
        j = s.find(q, i + 3)
        if j < 0:
            raise ValueError("unclosed string")
        body = s[i + 3:j]
        body = body[1:] if body.startswith("\n") else body
        if q == '"""':
            body = json.loads('"' + body.replace('"', '\\"').replace("\n", "\\n") + '"')
        return body, j + 3
    if i < n and s[i] == '"':
        j = i + 1
        while j < n and s[j] != '"':
            if s[j] == "\n":
                raise ValueError("unclosed string")
            j += 2 if s[j] == "\\" else 1
        return json.loads(s[i:j + 1]), j + 1
    if i < n and s[i] == "'":
        j = s.find("'", i + 1)
        if j < 0:
            raise ValueError("unclosed string")
        return s[i + 1:j], j + 1
    if i < n and s[i] == "[":
        out, i = [], i + 1
        while True:
            i = skip(i)
            if i < n and s[i] == "]":
                return out, i + 1
            v, i = toml_parse_value(s, i)
            out.append(v)
            i = skip(i)
            if i < n and s[i] == ",":
                i += 1
            elif i < n and s[i] == "]":
                return out, i + 1
            else:
                raise ValueError("bad array")
    if i < n and s[i] == "{":
        depth, j = 0, i
        while j < n:
            if s[j] in "\"'":
                _, j = toml_parse_value(s, j)
                continue
            if s[j] == "{":
                depth += 1
            elif s[j] == "}":
                depth -= 1
                if depth == 0:
                    return s[i:j + 1], j + 1                       # an inline table: kept as text
            j += 1
        raise ValueError("unclosed inline table")
    m = re.compile(r"[^\s,\]}#]+").match(s, i)
    if not m:
        raise ValueError("no value")
    word = m.group(0)
    return {"true": True, "false": False}.get(word, word), m.end()


def toml_quote(v):
    return json.dumps(v, ensure_ascii=False)          # a TOML basic string is JSON's string syntax


def toml_array(values):
    return "[" + ", ".join(toml_quote(v) if isinstance(v, str) else json.dumps(v) for v in values) + "]"


def bracket_depth(line):
    """How much a line opens [ ] outside strings and comments."""
    d, i, n = 0, 0, len(line)
    while i < n:
        ch = line[i]
        if ch == "#":
            break
        if ch in "\"'":
            j = line.find(ch, i + 1)
            while ch == '"' and j > 0 and line[j - 1] == "\\":
                j = line.find(ch, j + 1)
            i = n if j < 0 else j + 1
            continue
        d += 1 if ch == "[" else -1 if ch == "]" else 0
        i += 1
    return d


def toml_segments(text):
    """The file as [path, lines]: the root first, then each [table] with its lines (a header inside an open array is not one)."""
    segs = [[[], []]]
    depth = 0
    for line in text.splitlines():
        head = toml_header(line) if depth == 0 else None
        if head is not None:
            segs.append([head, [line]])
            continue
        segs[-1][1].append(line)
        depth = max(0, depth + bracket_depth(line))
    return segs


def toml_join(segs):
    lines = []
    for _, ls in segs:
        lines.extend(ls)
    while lines and not lines[-1].strip():
        lines.pop()
    return "\n".join(lines) + "\n" if lines else ""


def is_table(path, name):
    """[mcp_servers.<name>] and its sub-tables ([mcp_servers.<name>.env]), however the header is spelled."""
    return len(path) >= 2 and path[0] == "mcp_servers" and path[1] == name


def inline_entry(segs, name):
    """name = { ... } on one line under [mcp_servers] (or mcp_servers.name = { ... } at the root): (lines, index) or None."""
    for path, lines in segs:
        for i, line in enumerate(lines):
            m = re.match(r"^\s*(" + KEY + r"(?:\s*\.\s*" + KEY + r")*)\s*=\s*\{", line)
            if m and path + (toml_key_path(m.group(1)) or ["?"]) == ["mcp_servers", name]:
                return lines, i
    return None


def toml_table_values(lines):
    """command / args of a table's lines (the header first)."""
    body = "\n".join(lines[1:])
    out = {}
    for key in ("command", "args"):
        m = re.search(r"^[ \t]*" + key + r"[ \t]*=", body, re.M)
        if m:
            try:
                out[key] = toml_parse_value(body, m.end())[0]
            except ValueError:
                out[key] = None
    return out


def toml_inline_values(line):
    out = {}
    for key in ("command", "args", "env"):
        m = re.search(r"[{,]\s*" + key + r"\s*=", line)
        if m:
            try:
                out[key] = toml_parse_value(line, m.end())[0]
            except ValueError:
                pass
    return out


def codex_current(text, name=NAME):
    segs = toml_segments(text)
    for path, lines in segs:
        if path == ["mcp_servers", name]:
            return toml_table_values(lines)
    hit = inline_entry(segs, name)
    return toml_inline_values(hit[0][hit[1]]) if hit else None


def toml_set(lines, key, value_text):
    """Replace `key = ...` in a table's lines (a value over several lines too), else add it after the header."""
    text = "\n".join(lines)
    m = re.search(r"^[ \t]*" + key + r"[ \t]*=", text, re.M)
    if m:
        _, end = toml_parse_value(text, m.end())
        rest = text[end:]
        tail = re.match(r"[ \t]*(#[^\n]*)?", rest)
        text = text[:m.start()] + key + " = " + value_text + (" " + tail.group(1) if tail.group(1) else "") + rest[tail.end():]
        return text.split("\n")
    return [lines[0], key + " = " + value_text] + lines[1:]


def do_codex(path, python, bridge, mode, dry, backed_up):
    try:
        text = read_text(path) if os.path.isfile(path) else ""
    except OSError as ex:
        raise Failed(why(ex, path))
    try:
        segs = toml_segments(text)
        old_names = [n for n in LEGACY if ours("\n".join(l for p, ls in segs if is_table(p, n) for l in ls))]
        inline = inline_entry(segs, NAME)
        tables = [s for s in segs if s[0] == ["mcp_servers", NAME]]
        if mode == "remove":
            if not tables and not inline and not any(is_table(p, NAME) for p, _ in segs) and not old_names:
                return "unchanged", "not registered"
            if dry:
                return "would_remove", ""
            if inline:
                inline[0].pop(inline[1])
            write_text(path, toml_join([s for s in segs if not any(is_table(s[0], n) for n in [NAME] + old_names)]), backed_up)
            return "removed", ""
        # the base: our first table, else the inline entry, else an old name's table (its options move over)
        if tables:
            cur = toml_table_values(tables[0][1])
        elif inline:
            cur = toml_inline_values(inline[0][inline[1]])
        else:
            olds = [s for s in segs if old_names and s[0] == ["mcp_servers", old_names[0]]]
            cur = toml_table_values(olds[0][1]) if olds else None
        args = ["-I", bridge] + user_tail(cur)
        keep = [s for s in segs if not any(is_table(s[0], n) for n in old_names)]
        if tables:
            first = tables[0]
            # a second [mcp_servers.<name>] (another spelling of the header): Codex refuses the file, so it goes
            keep = [s for s in keep if s is first or s[0] != first[0]]
            first[1] = toml_set(toml_set(first[1], "command", toml_quote(python)), "args", toml_array(args))
            if inline:
                inline[0].pop(inline[1])
            new_text = toml_join(keep)
        else:
            env = ""
            if inline:
                value = (cur or {}).get("env")
                inline[0].pop(inline[1])
                env = "env = {}\n".format(value) if isinstance(value, str) else ""
            base = toml_join(keep)
            header = NAME if re.match(r"^[A-Za-z0-9_-]+$", NAME) else toml_quote(NAME)
            new_text = (base + "\n" if base.strip() else "") + "[mcp_servers.{}]\ncommand = {}\nargs = {}\nstartup_timeout_sec = 60\n{}".format(
                header, toml_quote(python), toml_array(args), env)
    except ValueError as ex:
        raise Failed("{} could not be read ({})".format(os.path.basename(path), ex))
    if new_text.strip() == text.strip():
        return "unchanged", "already registered"
    if dry:
        return "would_register", new_text
    write_text(path, new_text, backed_up)
    return "registered", ("replaces " + ", ".join(old_names)) if old_names else ""


# --------------------------------------------------------------------------- Claude Code

def claude_cli(exe, args, timeout=60):
    try:
        return run_tree([exe] + args, timeout)
    except subprocess.TimeoutExpired:
        raise Failed("the claude CLI did not answer in {} s".format(timeout))
    except OSError as ex:
        raise Failed("the claude CLI did not run: {}".format(ex))


def do_claude_code(python, bridge, mode, dry, backed_up):
    """Through the claude CLI when it is on PATH (Claude Code may be writing ~/.claude.json), else the file itself."""
    exe = which("claude")
    cfg = claude_code_path()
    if not exe and not os.path.isfile(cfg):
        return "not_found", "Claude Code not installed (no claude CLI, no ~/.claude.json)"
    extra = {"type": "stdio"}
    if not exe:
        return do_json(cfg, "mcpServers", python, bridge, extra, mode, dry, backed_up)
    data = load_json(cfg)[0] if os.path.isfile(cfg) else {}
    servers = data.get("mcpServers") if isinstance(data, dict) else None
    servers = servers if isinstance(servers, dict) else {}
    old = legacy_json(servers)
    if mode == "remove":
        if NAME not in servers and not old:
            return "unchanged", "not registered"
        if dry:
            return "would_remove", exe
        for n in [NAME] + old:
            claude_cli(exe, ["mcp", "remove", "--scope", "user", n])
        return "removed", ""
    base = servers.get(NAME)
    if base is None and old:
        base = servers[old[0]]
    new = wanted_entry(base, python, bridge, extra)
    if servers.get(NAME) == new and not old:
        return "unchanged", "already registered"
    if dry:
        return "would_register", json.dumps(new)
    for n in ([NAME] if NAME in servers else []) + old:
        claude_cli(exe, ["mcp", "remove", "--scope", "user", n])
    r = claude_cli(exe, ["mcp", "add-json", "--scope", "user", NAME, json.dumps(new)])
    if r.returncode != 0:                                          # an older CLI without add-json
        cmd = ["mcp", "add", "--scope", "user"]
        for k, v in sorted((new.get("env") or {}).items()):
            cmd += ["-e", "{}={}".format(k, v)]
        r = claude_cli(exe, cmd + [NAME, "--", python] + new["args"])
    if r.returncode != 0:
        raise Failed("claude mcp add: " + ((r.stderr or r.stdout).strip().splitlines() or ["failed"])[-1][:200])
    return "registered", "claude mcp add-json --scope user"


# --------------------------------------------------------------------------- one client

def client_current(key, path):
    kind, top = SPEC[key][2], SPEC[key][5]
    if kind == "toml":
        try:
            return codex_current(read_text(path)) if os.path.isfile(path) else None
        except OSError as ex:
            raise Failed(why(ex, path))
    return json_current(path, top)


RANK = {"error": 5, "needs_quit": 4, "stale": 3, "not_connected": 2, "connected": 1}


def check_client(key, python, bridge, explicit):
    """{client, label, found, status, path, current, wanted, reason, files} for --check."""
    _, label, kind, paths, found_fn, top, extra = SPEC[key]
    found = bool(found_fn())
    rec = {"client": key, "label": label, "found": found, "status": "not_found", "path": "", "current": None,
           "wanted": None, "reason": "", "files": []}
    worst = None
    for path in paths():
        try:
            cur = client_current(key, path)
            status, reason = judge(cur, python, bridge)
        except Failed as ex:
            cur, status, reason = None, "error", str(ex)
        except (OSError, ValueError) as ex:
            cur, status, reason = None, "error", "{}: {}".format(os.path.basename(path), ex)
        if not found and not explicit and cur is None and status != "error":
            continue                                               # nothing there and the app is not here: not_found
        f = {"path": path, "status": status, "current": cur, "reason": reason}
        rec["files"].append(f)
        if worst is None or RANK[status] > RANK[worst["status"]]:
            worst = f
    if worst is not None:
        rec.update(status=worst["status"], path=worst["path"], current=worst["current"], reason=worst["reason"])
    else:
        rec["path"] = (paths() or [""])[0]
    if python and bridge:
        rec["wanted"] = app_entry(top, wanted_entry(rec["current"], python, bridge, extra)) if kind != "toml" else \
            {"command": python, "args": ["-I", bridge] + user_tail(rec["current"])}
    if key == "claude-desktop" and rec["status"] in ("stale", "not_connected") and (found or explicit) and claude_desktop_running():
        rec["status"], rec["reason"] = "needs_quit", "Claude Desktop is running: quit it, then Connect"
    return rec


def write_client(key, python, bridge, mode, dry, force, explicit, backed_up):
    """[(status, path, detail)] for one client, None when it is not on this PC (and not named)."""
    _, label, kind, paths, found_fn, top, extra = SPEC[key]
    if not explicit and not found_fn():
        return None
    if kind == "claude-code":
        status, detail = do_claude_code(python, bridge, mode, dry, backed_up)
        if status == "not_found" and not explicit:
            return None
        return [(status, claude_code_path() if status != "not_found" else "", detail)]
    if kind == "toml":
        status, detail = do_codex(codex_path(), python, bridge, mode, dry, backed_up)
        return [(status, codex_path(), detail)]
    targets = paths()
    if key == "claude-desktop" and not dry and not force:
        change = False
        for path in targets:
            try:
                cur = json_current(path, top)
            except Failed:
                cur = None
            change = change or (cur is not None if mode == "remove" else cur != wanted_entry(cur, python, bridge, extra))
        if change and claude_desktop_running():
            return [("skipped", targets[0], QUIT_CLAUDE)]
    out = []
    for path in targets:
        try:
            status, detail = do_json(path, top, python, bridge, extra, mode, dry, backed_up)
        except Failed as ex:
            status, detail = "fail", str(ex)
        out.append((status, path, detail))
    return out


# --------------------------------------------------------------------------- main

def parse(argv):
    opts = {"clients": "all", "mode": "register", "dry": False, "force": False, "json": False, "bridge": None, "python": None}
    i = 0
    while i < len(argv):
        a = argv[i]
        if "=" in a and a.split("=", 1)[0] in ("--bridge", "--python", "--clients"):
            k, v = a.split("=", 1)
            opts[k[2:]] = v
        elif a in ("--bridge", "--python", "--clients"):
            if i + 1 >= len(argv):
                raise ValueError(a + " needs a value")
            opts[a[2:]] = argv[i + 1]
            i += 2
            continue
        elif a == "--check":
            opts["mode"] = "check"
        elif a == "--remove":
            opts["mode"] = "remove"
        elif a == "--dry-run":
            opts["dry"] = True
        elif a == "--force":
            opts["force"] = True
        elif a == "--json":
            opts["json"] = True
        elif not a.startswith("--") and opts["bridge"] is None:
            opts["bridge"] = a                       # positional, like the other T3Lab scripts: <bridge> <python>
        elif not a.startswith("--") and opts["python"] is None:
            opts["python"] = a
        i += 1
    return opts


def main(argv):
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")   # Windows: a pipe is the ANSI code page otherwise
    except (AttributeError, ValueError):
        pass
    try:
        o = parse(argv)
    except ValueError as ex:
        print(__doc__)
        print(json.dumps({"server": NAME, "error_code": "bad_arguments", "message": str(ex), "results": []}))
        return 2
    mode = o["mode"]
    if mode == "register" and (not o["bridge"] or not o["python"]):
        print(__doc__)
        print(json.dumps({"server": NAME, "error_code": "bad_arguments", "message": "--bridge and --python are needed", "results": []}))
        return 2
    bridge = (o["bridge"] or "").replace("\\", "/")
    python = o["python"] or ""
    explicit = o["clients"] != "all"
    wanted = ALL if not explicit else [c.strip().lower() for c in o["clients"].split(",") if c.strip()]
    results = []
    backed_up = set()
    exit_code = 0
    quiet = o["json"]

    def fail_code(code):
        return 1 if code in (0, CLAUDE_RUNNING) else code

    def report(key, label, status, path="", detail="", **more):
        rec = {"client": key, "label": label, "status": status, "path": path, "detail": detail}
        rec.update(more)
        results.append(rec)
        if quiet:
            return
        mark = {"registered": "OK  ", "unchanged": "OK  ", "removed": "OK  ", "not_registered": "--  ",
                "not_found": "--  ", "skipped": "SKIP", "fail": "FAIL", "stale": "OLD "}.get(status, "..  ")
        print("{} {:<20} {}{}".format(mark, label, status.replace("_", " "), (" - " + detail) if detail else "") +
              ("" if not path else "\n       " + path))

    for key in wanted:
        if key not in SPEC:
            report(key, key, "fail", "", "unknown client (known: " + ", ".join(ALL) + ")", state="error", reason="unknown client")
            exit_code = 2
            continue
        label = SPEC[key][1]
        if mode == "check":
            try:
                rec = check_client(key, python, bridge, explicit)
            except Exception as ex:                                 # noqa: BLE001 - one client never stops the others
                rec = {"client": key, "label": label, "found": True, "status": "error", "path": "", "current": None,
                       "wanted": None, "reason": "{}: {}".format(type(ex).__name__, ex), "files": []}
            if o["json"]:
                results.append(rec)
                continue
            if rec["status"] == "not_found" and not explicit:
                continue
            for f in rec["files"] or [{"path": rec["path"], "status": rec["status"], "reason": rec["reason"]}]:
                legacy = {"connected": "registered", "not_connected": "not_registered", "needs_quit": "not_registered",
                          "error": "fail"}.get(f["status"], f["status"])
                report(key, label, legacy, f["path"], f["reason"], state=f["status"], reason=f["reason"])
            continue
        try:
            done = write_client(key, python, bridge, mode, o["dry"], o["force"], explicit, backed_up)
        except Failed as ex:
            done = [("fail", (SPEC[key][3]() or [""])[0], str(ex))]
        except Exception as ex:                                     # noqa: BLE001 - one client never stops the others
            done = [("fail", "", "{}: {}".format(type(ex).__name__, ex))]
        for status, path, detail in done or []:
            if status == "skipped":
                state, reason = "needs_quit", "Claude Desktop is running: quit it, then Retry"
                exit_code = exit_code or CLAUDE_RUNNING
            elif status == "not_found":
                state, reason = "not_found", detail
            elif status == "fail":
                state, reason = "error", detail
                exit_code = fail_code(exit_code)
            elif o["dry"]:
                state, reason = "dry_run", ""
            else:
                try:                                                # read the file again: what is there now
                    cur = client_current(key, path)
                    if mode == "remove":
                        state, reason = ("not_connected", "") if cur is None else ("error", "Still in the file after removing")
                    else:
                        state, reason = judge(cur, python, bridge)
                        if state != "connected":
                            state, reason = "error", "Written, but the file reads back different ({})".format(reason or state)
                except (Failed, OSError, ValueError) as ex:
                    state, reason = "error", "Written, but the file does not read back: {}".format(ex)
                if state == "error":
                    exit_code = fail_code(exit_code)
            report(key, label, status, path, detail, state=state, reason=reason)
    if not results and not quiet:
        print("No MCP client found. Install Claude Desktop (claude.ai/download) or another MCP app, then run this again.")
    print(json.dumps({"server": NAME, "mode": mode, "results": results}, ensure_ascii=False))
    return exit_code


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
