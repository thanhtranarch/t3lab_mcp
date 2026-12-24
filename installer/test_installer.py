"""The common installer against a fake PC: fake zips with the real bridges and register_mcp.py. No network, no BIM app.

    python -I installer/test_installer.py

A fake powershell.exe stands in for Revit's own install.ps1 (the real one runs in the Windows job of ci.yml).
"""
import hashlib
import importlib.util
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FAILED = []
DATA = {"revit": "T3LabRevit", "autocad": "T3LabCAD", "sketchup": "T3LabSketchUp", "archicad": "T3LabArchicad", "tekla": "T3LabTekla"}
ZIPS = {"revit": "T3LabRevitMCP.zip", "autocad": "T3LabCAD.zip", "sketchup": "T3LabSketchUp.zip", "archicad": "T3LabArchicad.zip",
        "tekla": "T3LabTekla.zip"}


def check(label, ok, detail=""):
    print(("PASS " if ok else "FAIL ") + label + ("" if ok else "  -> " + str(detail)[:1500]))
    if not ok:
        FAILED.append(label)


def read(*parts):
    with open(os.path.join(ROOT, *parts), "rb") as f:
        return f.read()


def zipped(files):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        for name, data in files.items():
            z.writestr(name, data)
    return buf.getvalue()


def bridge_files(app):
    d = DATA[app]
    return {d + "/bridge.py": read("hosts", app, "bridge", "t3lab_{}_bridge.py".format(d[5:].lower())),
            d + "/t3lab-host.json": read("hosts", app, "bridge", "t3lab-host.json"),
            d + "/tools_snapshot.json": read("hosts", app, "bridge", "tools_snapshot.json"),
            d + "/register_mcp.py": read("shared", "scripts", "register_mcp.py")}


def make_release(folder, version):
    zips = {a: bridge_files(a) for a in DATA}
    zips["revit"] = {"T3LabRevitMCP/install.ps1": "# fake", "T3LabRevitMCP/addin/2026/x.dll": "x"}
    zips["autocad"]["T3LabCAD.bundle/PackageContents.xml"] = "<x/>"
    zips["sketchup"]["T3LabSketchUp/T3LabSketchUp.rbz"] = zipped({"t3lab_sketchup_mcp.rb": "# rb", "t3lab_sketchup_mcp/main.rb": "# main"})
    zips["tekla"]["T3LabTekla/agent/2025/T3LabTekla.exe"] = "exe"
    shas = {}
    for app, files in zips.items():
        data = zipped(files)
        shas[ZIPS[app]] = hashlib.sha256(data).hexdigest()
        with open(os.path.join(folder, ZIPS[app]), "wb") as f:
            f.write(data)
    pyz = os.path.join(folder, "t3lab-mcp.pyz")
    with open(pyz, "wb") as f:
        f.write(zipped({"__main__.py": read("installer", "__main__.py"), "t3lab_update.py": read("shared", "bridge", "t3lab_update.py"),
                        "release.json": json.dumps({"version": version, "assets": shas})}))
    return pyz


def main():
    t = tempfile.mkdtemp(prefix="t3lab_installer_")
    p = {k: os.path.join(t, k) for k in ("home", "appdata", "local", "files", "data", "bin", "dist")}
    for d in p.values():
        os.makedirs(d)
    version = read("VERSION").decode().strip()
    pyz = make_release(p["dist"], version)
    env = {"HOME": p["home"], "USERPROFILE": p["home"], "APPDATA": p["appdata"], "LOCALAPPDATA": p["local"], "ProgramFiles": p["files"],
           "ProgramData": p["data"], "PATH": p["bin"] + os.pathsep + "/usr/bin" + os.pathsep + "/bin", "T3LAB_CLAUDE_DESKTOP_RUNNING": "0"}
    for name in ("HTTPS_PROXY", "https_proxy"):
        env[name] = "http://127.0.0.1:9"                       # nowhere: nothing here may reach the network
    # the fake Revit installer copies the bridge like the real one
    fake = os.path.join(p["bin"], "powershell.exe")
    revit = os.path.join(t, "revit")
    for name, data in bridge_files("revit").items():
        os.makedirs(os.path.join(revit, "T3LabRevit"), exist_ok=True)
        with open(os.path.join(revit, name), "wb") as f:
            f.write(data)
    with open(fake, "w") as f:
        f.write('#!/bin/sh\necho "$@" >> "{}/ps.log"\ncp -r "{}/T3LabRevit" "$APPDATA/"\n'.format(t, revit))
    os.chmod(fake, 0o755)

    def run(*args, **more):
        r = subprocess.run([sys.executable, "-I", pyz] + list(args), capture_output=True, text=True, env=dict(env, **more), timeout=120,
                           stdin=subprocess.DEVNULL)
        return r.returncode, r.stdout + r.stderr

    def config():
        with open(os.path.join(p["home"], ".cursor", "mcp.json"), encoding="utf-8") as f:
            return json.load(f)["mcpServers"]
    try:
        code, out = run("install")
        check("no BIM app: says so, installs nothing", code == 1 and "no Revit" in out and os.listdir(p["appdata"]) == [], out)
        check("wrong words: exit 2", run("instal")[0] == 2 and run("install", "rhino")[0] == 2 and run("status", "--what")[0] == 2)
        code, out = run("update")
        check("update with nothing installed: says so", code == 1 and "nothing is installed" in out, out)

        for parts in (("Autodesk", "Revit 2026", "Revit.exe"), ("Autodesk", "AutoCAD 2025", "acad.exe"),
                      ("GRAPHISOFT", "Archicad 28", "x"), ("Tekla Structures", "2025.0", "x"), ("Autodesk", "Revit Viewer", "x")):
            path = os.path.join(p["files"], *parts)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            open(path, "w").close()
        for year in ("2019", "2024", "2026"):
            os.makedirs(os.path.join(p["appdata"], "SketchUp", "SketchUp " + year))
        os.makedirs(os.path.join(p["home"], ".cursor"))
        with open(os.path.join(p["home"], ".cursor", "mcp.json"), "w") as f:
            json.dump({"mcpServers": {"other": {"command": "x"}}}, f)

        code, out = run("install")
        check("the download is pinned to this release; offline: every app FAILED, exit 1", code == 1 and
              "/releases/download/v{}/T3LabCAD.zip".format(version) in out and out.count("FAILED") == 5, out)

        code, out = run("install", "--source", p["dist"])
        check("install: exit 0", code == 0, out)
        for app, folder in DATA.items():
            check(app + ": bridge installed", os.path.isfile(os.path.join(p["appdata"], folder, "bridge.py")), out)
        log = open(os.path.join(t, "ps.log")).read()
        check("Revit: its own install.ps1, no AI apps, this Python", "-NoClients" in log and "-Python " in log and "-Yes" in log, log)
        check("AutoCAD: bundle", os.path.isfile(os.path.join(p["appdata"], "Autodesk", "ApplicationPlugins", "T3LabCAD.bundle", "PackageContents.xml")))
        check("Tekla: agent", os.path.isfile(os.path.join(p["appdata"], "T3LabTekla", "agent", "2025", "T3LabTekla.exe")))
        have = [y for y in ("2019", "2024", "2026") if os.path.isfile(os.path.join(
            p["appdata"], "SketchUp", "SketchUp " + y, "SketchUp", "Plugins", "t3lab_sketchup_mcp", "main.rb"))]
        check("SketchUp: the extension in every version from 2021", have == ["2024", "2026"], have)
        names = set(config())
        check("Cursor has all five servers and kept its own", names == {"other", "t3lab-revit-mcp", "t3lab-cad-mcp", "t3lab-sketchup-mcp",
                                                                        "t3lab-archicad-mcp", "t3lab-tekla-mcp"}, names)
        cmd = open(os.path.join(p["local"], "T3LabMCP", "t3lab-mcp.cmd")).read()
        check("the program stays for later", os.path.isfile(os.path.join(p["local"], "T3LabMCP", "t3lab-mcp.pyz")) and sys.executable in cmd, cmd)

        code, out = run("status", "--json")
        rep = {a["app"]: a for a in json.loads(out)["apps"]}
        check("status --json: versions, clients, apps found", code == 0 and all(
            r["installed"] == version and r["clients"] == {"cursor": "connected"} and r["found"] for r in rep.values())
            and rep["revit"]["found"] == ["Revit 2026"], out)
        code, out = run("doctor")
        check("doctor: says that the app does not answer, and why", code == 0 and out.count("Answers  no: ") == 5, out)
        check("status for people", "AI apps  connected: cursor" in run("status")[1])

        # a zip that is not the release's: only checked for downloads, --source is the user's own choice
        spec = importlib.util.spec_from_file_location("t3lab_update", os.path.join(ROOT, "shared", "bridge", "t3lab_update.py"))
        u = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(u)
        sys.modules["t3lab_update"] = u
        spec = importlib.util.spec_from_file_location("installer_main", os.path.join(ROOT, "installer", "__main__.py"))
        m = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(m)
        m.APPDATA, m.HOME = p["appdata"], os.path.join(p["local"], "T3LabMCP")
        seen = []

        def no_net(url, dest, sha=None, **kw):
            seen.append((url, sha))
            raise u.UpdateError("refused")
        real, u.download = u.download, no_net
        try:
            m.install_app("tekla", {"version": "9.9.9", "assets": {"T3LabTekla.zip": "ab"}}, None, t)
        except u.UpdateError:
            pass
        u.download = real
        check("a download is checked against the SHA-256 of the release", seen == [
            ("https://github.com/thanhtranarch/t3lab_mcp/releases/download/v9.9.9/T3LabTekla.zip", "ab")], seen)
        ran = []
        newer = os.path.join(t, "newer")
        os.makedirs(newer)
        new_pyz = make_release(newer, "99.0.0")
        m.update({"tekla": version, "revit": "100.0.0"}, newest=new_pyz, run=lambda c: ran.append(c) or 0)
        check("update: the newest program installs its own release, only what is older", ran and ran[0][2:] == [
            new_pyz, "install", "--no-clients", "tekla"], ran)
        check("update: nothing newer, nothing runs", m.update({"tekla": version}, newest=pyz, run=lambda c: 1 / 0) == 0)

        old_env = os.environ.get("LOCALAPPDATA")
        os.environ["LOCALAPPDATA"] = "/u/Th\u00e0nh/Local"
        text, other = m.launcher("/u/Th\u00e0nh/Local/T3LabMCP/python/python.exe"), m.launcher("/\u00e9/python.exe")
        os.environ.pop("LOCALAPPDATA") if old_env is None else os.environ.update(LOCALAPPDATA=old_env)
        check("t3lab-mcp.cmd: a user name with accents, the console's code page left alone", "%LOCALAPPDATA%/T3LabMCP" in text and
              "chcp" not in text and text.isascii() and "chcp 65001" in other, text)

        # Claude Desktop open: not written now, a waiting copy adds it; here it is told not to wait long
        os.makedirs(os.path.join(p["appdata"], "Claude"))
        desktop = os.path.join(p["appdata"], "Claude", "claude_desktop_config.json")
        answers, real_register = iter([3, 0, 0]), m.register
        m.register = lambda app, *a: (next(answers), [])
        check("--wait: tries again until Claude Desktop has quit, then once more", m.wait_for_claude(["tekla"], pause=0) == 0
              and next(answers, "none left") == "none left")
        m.register = real_register
        code, out = run("connect", "tekla")
        check("connect: Claude Desktop added", code == 0 and "t3lab-tekla-mcp" in open(desktop).read(), out)

        code, out = run("remove")
        check("remove without a Yes: nothing changes", code == 1 and "Nothing changed" in out and os.path.isdir(
            os.path.join(p["appdata"], "T3LabTekla")), out)
        code, out = run("remove", "tekla", "--yes", T3LAB_CLAUDE_DESKTOP_RUNNING="1")
        check("remove with Claude Desktop open: kept", code == 1 and "kept" in out and os.path.isdir(os.path.join(p["appdata"], "T3LabTekla")), out)
        code, out = run("remove", "--yes")
        left = [f for f in DATA.values() if os.path.exists(os.path.join(p["appdata"], f))]
        check("remove --yes: folders, extension and entries gone, the user's own server kept", code == 0 and not left and set(config()) == {"other"}
              and not os.path.exists(os.path.join(p["appdata"], "SketchUp", "SketchUp 2026", "SketchUp", "Plugins", "t3lab_sketchup_mcp"))
              and "t3lab" not in open(desktop).read(), (left, out))
    finally:
        shutil.rmtree(t, ignore_errors=True)
    print("\n{} failure(s)".format(len(FAILED)))
    return 1 if FAILED else 0


if __name__ == "__main__":
    sys.exit(main())
