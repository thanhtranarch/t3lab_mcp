"""T3Lab MCP: install, connect, check, update and remove the T3Lab MCP servers. No T3Lab Harness, no Revit, no SDK, no admin needed.

    t3lab-mcp install [app ...]   the apps named, else every BIM app found on this PC (all = all five), and connect the AI apps
        --clients a,b             only these AI apps      --no-clients   connect none
        --source DIR              release zips from a folder instead of GitHub (offline)
    t3lab-mcp connect [app ...]   write the servers into the AI apps again   (--clients a,b)
    t3lab-mcp status  [--json]    what is installed and which AI apps are connected; changes nothing
    t3lab-mcp doctor  [--json]    status, and does each BIM app answer
    t3lab-mcp update              the newest release, for the apps that are installed
    t3lab-mcp remove [app ...]    take the servers out of the AI apps and delete the add-ins (--yes: do not ask)

app: revit autocad sketchup archicad tekla.
Ships as t3lab-mcp.pyz in the release, with the version and the SHA-256 of that release's zips inside (release.json), so it
installs exactly that release; install.ps1 finds or downloads a Python and starts it. Standard library only, Python 3.8+.
Exit: 0 done, 1 something failed, 2 wrong arguments, 3 done except Claude Desktop, which is open (it is added when it quits).
"""
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

import t3lab_update as u

APPS = {"revit": "Revit", "autocad": "AutoCAD", "sketchup": "SketchUp", "archicad": "Archicad", "tekla": "Tekla"}
APPDATA = os.environ.get("APPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Roaming")
HOME = os.path.join(os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local"), "T3LabMCP")
ME = os.path.abspath(sys.argv[0])
QUIT_CLAUDE = 3                          # register_mcp.py: Claude Desktop is running
NO_WINDOW = 0x08000000 if os.name == "nt" else 0
FIRST_CALL = {"revit": "get_revit_context", "autocad": "get_status", "sketchup": "get_status", "archicad": "get_status", "tekla": "get_status"}
AFTER = {
    "revit": "Restart Revit: panel T3Lab MCP on the Add-Ins tab. Asked about an unsigned add-in? Choose Always Load.",
    "autocad": "Restart AutoCAD (or Civil 3D): panel T3Lab MCP on the Add-ins tab.",
    "sketchup": "Restart SketchUp: Extensions > T3Lab MCP.",
    "archicad": "Open a project in Archicad. Some tools also need the free Tapir add-on.",
    "tekla": "Open a model in Tekla Structures. No restart needed.",
}


class Stop(Exception):
    """The command cannot go on: one sentence for the user."""


def release():
    """{"version", "assets": {zip: sha256}} of the release this .pyz belongs to."""
    if zipfile.is_zipfile(ME):
        with zipfile.ZipFile(ME) as z:
            if "release.json" in z.namelist():
                return json.loads(z.read("release.json").decode("utf-8"))
    raise Stop("this copy was not made by tools/dev.py installer: use the t3lab-mcp.pyz of a release")


# --------------------------------------------------------------------------- what is on this PC

def program_files():
    return [p for p in {os.environ.get("ProgramFiles"), os.environ.get("ProgramW6432")} if p]


def found_apps():
    """{app: [versions]} of the BIM apps on this PC."""
    data = os.environ.get("ProgramData") or r"C:\ProgramData"
    out = {a: set() for a in APPS}
    looks = {"revit": ("Autodesk", "Revit 20*", "Revit.exe"), "autocad": ("Autodesk", "AutoCAD 20*", "acad.exe"),
             "sketchup": ("SketchUp", "SketchUp 20*"), "archicad": ("GRAPHISOFT", "Archicad*"), "tekla": ("Tekla Structures", "20*")}
    for root in program_files():
        for app, parts in looks.items():
            for path in glob.glob(os.path.join(glob.escape(root), *parts)):
                out[app].add(os.path.relpath(path, root).split(os.sep)[1])       # the folder with the version in its name
    for path in glob.glob(os.path.join(glob.escape(APPDATA), "SketchUp", "SketchUp 20*")):
        out["sketchup"].add(os.path.basename(path))
    for path in glob.glob(os.path.join(glob.escape(data), "Trimble", "Tekla Structures", "20*")):
        out["tekla"].add(os.path.basename(path))
    return {a: sorted(v) for a, v in out.items()}


def data_dir(app):
    return u.data_dir(APPS[app], APPDATA)


def installed():
    """{app: version} of the T3Lab MCPs in this user's folders."""
    out = {}
    for app in APPS:
        try:
            with open(os.path.join(data_dir(app), "bridge.py"), encoding="utf-8") as f:
                m = re.search(r'^BRIDGE_VERSION = "([^"]+)"', f.read(), re.M)
            out[app] = m.group(1) if m else "unknown"
        except OSError:
            continue
    return out


def capture(cmd, timeout=180):
    """(exit code, stdout) with no console window."""
    try:
        p = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL, timeout=timeout,
                           creationflags=NO_WINDOW)
        return p.returncode, p.stdout.decode("utf-8", "replace")
    except (OSError, subprocess.SubprocessError) as ex:
        return 1, json.dumps({"error": str(ex)})


def last_json(text):
    for line in reversed(text.strip().splitlines()):
        try:
            return json.loads(line)
        except ValueError:
            continue
    try:
        return json.loads(text)
    except ValueError:
        return {}


def register(app, *args):
    """register_mcp.py of an installed app: (exit code, its results)."""
    here = data_dir(app)
    script = os.path.join(here, "register_mcp.py")
    if not os.path.isfile(script):
        raise Stop("{} is missing: run t3lab-mcp install {}".format(script, app))
    # a Python this MCP brought along itself stays the one its AI apps run
    own = os.path.join(here, "python", "python.exe")
    python = own if os.path.isfile(own) else u.console_python()
    code, out = capture([u.console_python(), "-I", script, "--bridge", os.path.join(here, "bridge.py"), "--python", python] + list(args))
    return code, last_json(out).get("results") or []


# --------------------------------------------------------------------------- install

def sketchup_folders():
    """SketchUp's Plugins folder of every version this user has opened (2021 or later), made when missing."""
    out = []
    for path in sorted(glob.glob(os.path.join(glob.escape(APPDATA), "SketchUp", "SketchUp 20*"))):
        year = re.search(r"SketchUp (\d{4})$", path)
        if year and int(year.group(1)) >= 2021 and os.path.isdir(path):
            plugins = os.path.join(path, "SketchUp", "Plugins")
            os.makedirs(plugins, exist_ok=True)
            out.append(plugins)
    return out


def install_app(app, rel, source, work):
    host = APPS[app]
    name = u.HOSTS[host]["assets"][0]
    sha = rel["assets"][name]
    if source:
        package = os.path.join(source, name)
        if not os.path.isfile(package):
            raise Stop("{} is not in {}".format(name, source))
    else:
        url = "https://github.com/{}/{}/releases/download/v{}/{}".format(u.OWNER, u.REPO, rel["version"], name)
        print("  Download " + url, flush=True)
        package = u.download(url, os.path.join(work, name), sha)
    info = dict(state="update", installable=True, latest=rel["version"], tag="v" + rel["version"], assets={name: dict(sha256=sha)})
    result = u.apply(host, info, package, os.path.join(work, app), APPDATA,
                     plugins=sketchup_folders() if app == "sketchup" else None, say=lambda s: print("  " + s.strip(), flush=True))
    if not result["ok"]:
        raise Stop("; ".join(result["steps"] + ["in use: " + p for p in result["in_use"]]))


def launcher(python):
    """The .cmd. cmd.exe reads it in the console's code page, so a user name with accents is written as its variable; only
    another path with accents needs chcp (which stays on in the user's console)."""
    for name in ("LOCALAPPDATA", "APPDATA", "USERPROFILE", "ProgramFiles"):
        folder = os.environ.get(name)
        if folder and os.path.normcase(python).startswith(os.path.normcase(folder.rstrip("\\/") + os.sep)):
            python = "%{}%{}".format(name, python[len(folder.rstrip("\\/")):])
            break
    utf8 = "" if all(ord(c) < 128 for c in python) else "chcp 65001 >nul\n"
    return '@echo off\n{}"{}" -I "%~dp0t3lab-mcp.pyz" %*\n'.format(utf8, python)


def keep_me():
    """This program next to its Python, for later: %LOCALAPPDATA%\\T3LabMCP\\t3lab-mcp.cmd status"""
    os.makedirs(HOME, exist_ok=True)
    mine = os.path.join(HOME, "t3lab-mcp.pyz")
    if os.path.normcase(ME) != os.path.normcase(mine):
        shutil.copyfile(ME, mine + ".part")
        os.replace(mine + ".part", mine)
    with open(os.path.join(HOME, "t3lab-mcp.cmd"), "w", encoding="utf-8", newline="\r\n") as f:
        f.write(launcher(u.console_python()))


def install(apps, clients, source):
    rel = release()
    if not apps:
        apps = [a for a, versions in found_apps().items() if versions]
        if not apps:
            raise Stop("no Revit, AutoCAD, SketchUp, Archicad or Tekla Structures found. Name the app to install for it anyway: "
                       "t3lab-mcp install revit")
    print("T3Lab MCP {}: {}".format(rel["version"], ", ".join(APPS[a] for a in apps)))
    keep_me()
    failed, done = [], []
    work = tempfile.mkdtemp(prefix="t3lab-mcp-")
    try:
        for app in apps:
            print("\n== " + APPS[app], flush=True)
            try:
                install_app(app, rel, source, work)
                done.append(app)
            except (Stop, u.UpdateError, OSError) as ex:
                print("  FAILED: {}".format(ex))
                failed.append(app)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    code = connect(done, clients) if done and clients else 0
    if done:
        print("\n== What you do now")
        for app in done:
            print("  " + AFTER[app])
        if clients:
            print("  Restart the AI apps, then ask one: \"Use {} from {}.\"".format(FIRST_CALL[done[0]], server(done[0])))
        print("  Check later: \"{}\" status".format(os.path.join(HOME, "t3lab-mcp.cmd")))
    if failed:
        print("\nNot installed: " + ", ".join(APPS[a] for a in failed))
        return 1
    return code


def server(app):
    try:
        with open(os.path.join(data_dir(app), "t3lab-host.json"), encoding="utf-8") as f:
            return json.load(f)["mcp"]["serverName"]
    except (OSError, ValueError, KeyError):
        return app


# --------------------------------------------------------------------------- AI apps

STATES = {"connected": "connected", "needs_quit": "waits until Claude Desktop is closed", "error": "FAILED"}


def connect(apps, clients):
    """Write each app's server into the AI apps. 0, 1 (one failed) or 3 (Claude Desktop is open: added when it quits)."""
    print("\n== AI apps", flush=True)
    code, any_client = 0, False
    for app in apps:
        exit_code, results = register(app, "--clients", clients)
        by = {}
        for r in results:
            by.setdefault(r.get("state"), []).append(r["label"] + (" ({})".format(r["reason"]) if r.get("state") == "error" else ""))
            any_client = True
        for state, labels in by.items():
            print("  {}: {} - {}".format(server(app), STATES.get(state, state), ", ".join(dict.fromkeys(labels))))
        if exit_code == QUIT_CLAUDE:
            code = code or QUIT_CLAUDE
        elif exit_code:
            code = 1
    if not any_client:
        print("  No AI app found on this PC. Install one (Claude, Codex, Cursor, VS Code, ...), then: t3lab-mcp connect")
    if any_client and code == QUIT_CLAUDE:
        wait_in_background(apps)
        print("  Claude Desktop is open and would undo the change: quit it (tray icon > Quit) and open it again. It is added when it quits.")
    return code


def wait_in_background(apps):
    """A hidden copy of this program that adds Claude Desktop once it has quit."""
    pyz = os.path.join(HOME, "t3lab-mcp.pyz")
    flags = NO_WINDOW | (0x00000200 if os.name == "nt" else 0)
    try:
        subprocess.Popen([u.console_python(), "-I", pyz if os.path.isfile(pyz) else ME, "connect", "--wait"] + list(apps),
                         stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, close_fds=True, creationflags=flags)
    except OSError as ex:
        print("  Could not wait for it ({}): quit it, then run t3lab-mcp connect".format(ex))


def wait_for_claude(apps, hours=4, pause=10):
    """Until Claude Desktop has quit; then a second time, in case it saved its config while it closed."""
    end = time.time() + hours * 3600
    while time.time() < end:
        if all(register(app, "--clients", "claude-desktop")[0] != QUIT_CLAUDE for app in apps):
            time.sleep(3)
            return 1 if any(register(app, "--clients", "claude-desktop")[0] for app in apps) else 0
        time.sleep(pause)
    return QUIT_CLAUDE


# --------------------------------------------------------------------------- status

def report(deep):
    found, have = found_apps(), installed()
    out = {"version": release()["version"], "python": u.console_python(), "apps": []}
    for app in APPS:
        rec = {"app": app, "found": found[app], "installed": have.get(app), "clients": {}}
        if app in have:
            rec["server"] = server(app)
            try:
                rec["clients"] = {r["client"]: r["status"] for r in register(app, "--check", "--json")[1] if r["status"] != "not_found"}
            except Stop as ex:
                rec["problem"] = str(ex)
            if deep:
                state = last_json(capture([u.console_python(), "-I", os.path.join(data_dir(app), "bridge.py"), "status"], 60)[1])
                rec["answers"] = bool(state.get("instances"))
                if not rec["answers"]:
                    rec["hint"] = state.get("hint") or "no answer from bridge.py status"
        out["apps"].append(rec)
    return out


def show(rep, deep):
    print("T3Lab MCP {} · Python {}".format(rep["version"], rep["python"]))
    for r in rep["apps"]:
        if not r["found"] and not r["installed"]:
            continue
        print("\n{}  ({})".format(APPS[r["app"]], ", ".join(r["found"]) or "app not found on this PC"))
        if not r["installed"]:
            print("  MCP      not installed: t3lab-mcp install " + r["app"])
            continue
        old = u.is_newer(rep["version"], r["installed"])
        print("  MCP      {}{}".format(r["installed"], " (older than {}: t3lab-mcp install {})".format(rep["version"], r["app"]) if old else ""))
        by = {}
        for c, s in r["clients"].items():
            by.setdefault(s, []).append(c)
        for s in sorted(by):
            print("  AI apps  {}: {}".format(s.replace("_", " "), ", ".join(by[s])))
        if not by:
            print("  AI apps  " + r.get("problem", "none found on this PC"))
        if deep:
            print("  Answers  " + ("yes" if r["answers"] else "no: " + r["hint"]))
    if not any(r["found"] or r["installed"] for r in rep["apps"]):
        print("\nNo BIM app and no T3Lab MCP on this PC.")
    return 0


# --------------------------------------------------------------------------- update, remove

def update(have, newest=None, run=subprocess.call):
    """Download the newest t3lab-mcp.pyz and let it install its own release."""
    if not have:
        raise Stop("nothing is installed yet: t3lab-mcp install")
    work = tempfile.mkdtemp(prefix="t3lab-mcp-")
    try:
        pyz = newest or u.download("https://github.com/{}/{}/releases/latest/download/t3lab-mcp.pyz".format(u.OWNER, u.REPO),
                                   os.path.join(work, "t3lab-mcp.pyz"))
        with zipfile.ZipFile(pyz) as z:
            version = json.loads(z.read("release.json").decode("utf-8"))["version"]
        old = [a for a in have if u.is_newer(version, have[a])]
        if not old:
            print("You have the latest version ({}).".format(version))
            return 0
        # AI app entries are kept as they are: they point at the same bridge.py
        return run([u.console_python(), "-I", pyz, "install", "--no-clients"] + old)
    finally:
        shutil.rmtree(work, ignore_errors=True)


def folders(app):
    out = [data_dir(app)]
    if app == "autocad":
        out.append(os.path.join(APPDATA, "Autodesk", "ApplicationPlugins", "T3LabCAD.bundle"))
    if app == "sketchup":
        for plugins in u.sketchup_plugins(APPDATA):
            out += [os.path.join(plugins, "t3lab_sketchup_mcp"), os.path.join(plugins, "t3lab_sketchup_mcp.rb")]
    if app == "revit":
        out += glob.glob(os.path.join(glob.escape(APPDATA), "Autodesk", "Revit", "Addins", "20*", "T3LabRevit.addin"))
    return [p for p in out if os.path.exists(p)]


def remove(apps, yes):
    have = installed()
    apps = [a for a in (apps or have) if a in have]
    if not apps:
        raise Stop("nothing to remove")
    print("This deletes, with the T3Lab settings and logs in them:")
    for app in apps:
        for path in folders(app):
            print("  " + path)
    if not yes:
        try:
            yes = input("Remove {}? [y/N] ".format(", ".join(APPS[a] for a in apps))).strip().lower() in ("y", "yes")
        except EOFError:
            yes = False
        if not yes:
            print("Nothing changed.")
            return 1
    code = 0
    for app in apps:
        exit_code = register(app, "--remove")[0]
        if exit_code == QUIT_CLAUDE:                  # its entry would stay and point at a bridge that is gone
            print("{}: kept. Quit Claude Desktop (tray icon > Quit), then run this again.".format(APPS[app]))
            code = 1
            continue
        if app == "tekla":
            u.stop_tekla_agents(subprocess.call)
        left = []
        for path in folders(app):
            if os.path.isdir(path):
                shutil.rmtree(path, ignore_errors=True)
            else:
                try:
                    os.remove(path)
                except OSError:
                    pass
            if os.path.exists(path):
                left.append(path)
        if left:
            print("{}: some files are in use. Close it and delete: {}".format(APPS[app], ", ".join(left)))
            code = 1
        else:
            print("{}: removed{}".format(APPS[app], "" if exit_code == 0 else " (an AI app config could not be changed: see t3lab-mcp status)"))
            code = code or (1 if exit_code else 0)
    return code


# --------------------------------------------------------------------------- command line

def parse(argv):
    opts, words, i = {}, [], 0
    known = {"clients": True, "source": True, "no-clients": False, "yes": False, "json": False, "wait": False}
    while i < len(argv):
        a = argv[i]
        if a.startswith("--"):
            key, eq, value = a[2:].partition("=")
            if key not in known:
                raise ValueError("unknown option " + a)
            if known[key] and not eq:
                i += 1
                if i >= len(argv):
                    raise ValueError(a + " needs a value")
                value = argv[i]
            opts[key] = value if known[key] else True
        else:
            words += [w.lower() for w in a.replace(",", " ").split()]
        i += 1
    return words, opts


def main(argv):
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass
    try:
        words, opts = parse(argv)
        command = words.pop(0) if words else "status"
        apps = list(APPS) if words == ["all"] else words
        unknown = [a for a in apps if a not in APPS]
        if command not in ("install", "connect", "status", "doctor", "update", "remove"):
            raise ValueError("unknown command " + command)
        if unknown:
            raise ValueError("unknown app {} (known: {})".format(", ".join(unknown), " ".join(APPS)))
    except ValueError as ex:
        print(__doc__)
        print("{}".format(ex))
        return 2
    try:
        if command in ("status", "doctor"):
            rep = report(command == "doctor")
            if opts.get("json"):
                print(json.dumps(rep))                 # ASCII: PowerShell 5.1 reads a pipe in the console's code page
                return 0
            return show(rep, command == "doctor")
        if command == "install":
            return install(apps, None if opts.get("no-clients") else opts.get("clients", "all"), opts.get("source"))
        have = installed()
        if command == "update":
            return update(have)
        if command == "remove":
            return remove(apps, bool(opts.get("yes")))
        apps = [a for a in (apps or have) if a in have]
        if not apps:
            raise Stop("nothing is installed yet: t3lab-mcp install")
        return wait_for_claude(apps) if opts.get("wait") else connect(apps, opts.get("clients", "all"))
    except (Stop, u.UpdateError) as ex:
        print("t3lab-mcp: {}".format(ex))
        return 1
    except KeyboardInterrupt:
        return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
