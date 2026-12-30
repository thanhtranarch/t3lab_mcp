"""Build, test and package the five T3Lab MCPs from this repository.

    python tools/dev.py stage   [host ...]     build/<host>/ = shared/ + hosts/<host>/ (one complete tree per app)
    python tools/dev.py build   [host ...]     stage, then the C# add-in / agent for every version of the app (.NET 10 SDK)
    python tools/dev.py test    [host ...]     stage, then the tests that need no host app
        --no-dotnet     without the C# tests
        --python-only   only the Python tests that also run on Windows (bridge, registration, settings, update)
    python tools/dev.py package [host ...]     stage, then the release files into dist/ (build first)
    python tools/dev.py installer              dist/t3lab-mcp.pyz + install.ps1 for the zips in dist/ (package all five first)
    python tools/dev.py version                every place that names the version agrees with VERSION
    python tools/dev.py version X.Y.Z          write a new version everywhere

host: revit autocad sketchup archicad tekla (default: all). Edit files in shared/ and hosts/, never in build/.
A file in hosts/<host>/ wins over the same path in shared/. Standard library only, Python 3.8+.
"""
import glob
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BUILD = os.path.join(ROOT, "build")
DIST = os.path.join(ROOT, "dist")
MANIFEST = ".staged.json"
PY = [sys.executable, "-I"]
RUBY = ["ruby", "--disable=gems"]       # only what Ruby itself brings: a gem that SketchUp does not ship fails here
DOTNET_TESTS = [["dotnet", "run", "--project", "tests/conductor_test", "-nologo"],
                ["dotnet", "run", "--project", "tests/preview_test", "-nologo"]]
# the same Python tests in every host, also run on Windows
COMMON = ["tests/smoke_bridge.py", "tests/test_register.py", "tests/test_settings.py", "tests/test_update.py",
          "tests/test_clients.py"]
ALSO = ["tests/test_cursor_layout.py", "tests/test_host_descriptor.py"]


def cs(projects, prop, versions):
    return [["dotnet", "build", "src/{0}/{0}.csproj".format(p), "-c", "Release", "-nologo", "-v", "q",
             "-p:{}={}".format(prop, v), "-warnaserror"] for v in versions for p in projects]


HOSTS = {
    "revit": dict(
        build=cs(["T3LabRevit.Core", "T3LabRevit.Loader", "T3LabRevit.Scripting"], "RevitYear", range(2022, 2028)),
        dotnet=DOTNET_TESTS,
        python=["scripts/check_tool_scopes.py", "scripts/gen_tools_snapshot.py --check", "tests/test_create_view_kinds.py",
                "tests/test_smoke_live.py"],
        version=["src/Directory.Build.props", "src/T3LabRevit.Core/Entry.cs", "bridge/t3lab-host.json", "bridge/t3lab_revit_bridge.py"]),
    "autocad": dict(
        build=cs(["T3LabCAD.Core", "T3LabCAD.Loader"], "AcadSeries", ["R24", "R25", "R26"]),
        dotnet=DOTNET_TESTS,
        python=["scripts/check_tool_scopes.py", "scripts/gen_tools_snapshot.py --check", "tests/test_package.py"],
        version=["src/Directory.Build.props", "src/T3LabCAD.Core/Entry.cs", "bundle/PackageContents.xml", "bridge/t3lab-host.json",
                 "bridge/t3lab_cad_bridge.py"]),
    "sketchup": dict(
        ruby=["tests/test_conductor.rb", "tests/test_preview.rb", "tests/test_cursor_layout.rb", "scripts/gen_tools_snapshot.rb --check"],
        version=["src/t3lab_sketchup_mcp.rb", "bridge/t3lab-host.json", "bridge/t3lab_sketchup_bridge.py", "tests/smoke_bridge.py",
                 "tests/fake_sketchup.rb"]),
    "archicad": dict(
        python=["scripts/gen_tools_snapshot.py --check", "tests/test_preview.py", "tests/test_show_on_model.py",
                "tests/test_tapir_commands.py"],
        version=["bridge/t3lab-host.json", "bridge/t3lab_archicad_bridge.py", "tests/smoke_bridge.py"]),
    "tekla": dict(
        build=cs(["T3LabTekla.Agent"], "TeklaVersion", range(2023, 2027)),
        dotnet=DOTNET_TESTS + [PY + ["scripts/gen_tools_snapshot.py", "--check"]],      # runs the agent's net8.0 build
        version=["src/T3LabTekla.Agent/T3LabTekla.Agent.csproj", "src/T3LabTekla.Agent/Entry.cs", "bridge/t3lab-host.json",
                 "bridge/t3lab_tekla_bridge.py", "tests/smoke_bridge.py", "tests/mock_tekla.py"]),
}
OUTPUT = {"bin", "obj", "build", "dist", "__pycache__", ".vs"}        # made by a build, never staged


def files(top):
    """{relative path: full path} of the sources under top."""
    out = {}
    for folder, dirs, names in os.walk(top):
        dirs[:] = sorted(d for d in dirs if d not in OUTPUT)
        for n in names:
            if not n.endswith(".pyc"):
                full = os.path.join(folder, n)
                out[os.path.relpath(full, top).replace(os.sep, "/")] = full
    return out


def read(path):
    with open(path, "rb") as f:
        return f.read()


def stage(host):
    """build/<host>/: changed files only, so a C# build stays incremental; a file gone from the sources goes here too."""
    want = files(os.path.join(ROOT, "shared"))
    want.update(files(os.path.join(ROOT, "hosts", host)))
    dest = os.path.join(BUILD, host)
    manifest = os.path.join(dest, MANIFEST)
    before = json.loads(read(manifest).decode("utf-8")) if os.path.isfile(manifest) else []
    for rel in set(before) - set(want):
        if os.path.isfile(os.path.join(dest, rel)):
            os.remove(os.path.join(dest, rel))
    for rel, src in want.items():
        to = os.path.join(dest, rel)
        if not os.path.isfile(to) or read(to) != read(src):
            os.makedirs(os.path.dirname(to), exist_ok=True)
            shutil.copyfile(src, to)
    with open(manifest, "w", encoding="utf-8") as f:
        json.dump(sorted(want), f)
    return dest


def run(cmd, cwd):
    print("$ " + " ".join(os.path.basename(c) if c == sys.executable else c for c in cmd), flush=True)
    return subprocess.call(cmd, cwd=cwd)


def script(line, runner):
    return runner + line.split()


def build(host):
    tree = stage(host)
    for cmd in HOSTS[host].get("build", []):
        if run(cmd, tree):
            return ["{}: {}".format(host, " ".join(cmd[1:3] + cmd[-2:-1]))]
    return []


def test(host, dotnet=True, python_only=False):
    tree = stage(host)
    h = HOSTS[host]
    if python_only:
        cmds = [script(t, PY) for t in COMMON]
        if host == "sketchup" and os.name == "nt":
            cmds = cmds[1:]                                    # its smoke test runs the Ruby server
    else:
        cmds = [script(t, PY) for t in COMMON + ALSO + h.get("python", [])] + [script(t, RUBY) for t in h.get("ruby", [])]
        if h.get("ruby"):
            cmds += [["ruby", "-wc", f] for f in sorted(files(tree)) if f.endswith(".rb")]
        if dotnet:
            cmds += h.get("dotnet", [])
    return ["{}: {}".format(host, " ".join(c for c in cmd if c not in PY)) for cmd in cmds if run(cmd, tree)]


def package(host):
    tree = stage(host)
    shutil.rmtree(os.path.join(tree, "dist"), ignore_errors=True)
    if run([sys.executable, "scripts/package.py"], tree):
        return [host + ": scripts/package.py"]
    os.makedirs(DIST, exist_ok=True)
    for path in glob.glob(os.path.join(tree, "dist", "*")):
        shutil.copyfile(path, os.path.join(DIST, os.path.basename(path)))
        print("dist/" + os.path.basename(path))
    return []


def installer():
    """The common installer: installer/ + the shared updater + the version and the SHA-256 of this release's zips."""
    zips = ("T3LabRevitMCP.zip", "T3LabCAD.zip", "T3LabSketchUp.zip", "T3LabArchicad.zip", "T3LabTekla.zip")
    missing = [z for z in zips if not os.path.isfile(os.path.join(DIST, z))]
    if missing:
        return ["installer: package first, dist/ has no " + ", ".join(missing)]
    release = {"version": read(os.path.join(ROOT, "VERSION")).decode("utf-8").strip(),
               "assets": {z: hashlib.sha256(read(os.path.join(DIST, z))).hexdigest() for z in zips}}
    with zipfile.ZipFile(os.path.join(DIST, "t3lab-mcp.pyz"), "w", zipfile.ZIP_DEFLATED) as z:
        z.write(os.path.join(ROOT, "installer", "__main__.py"), "__main__.py")
        z.write(os.path.join(ROOT, "shared", "bridge", "t3lab_update.py"), "t3lab_update.py")
        z.writestr("release.json", json.dumps(release, indent=2))
    shutil.copyfile(os.path.join(ROOT, "installer", "install.ps1"), os.path.join(DIST, "install.ps1"))
    print("dist/t3lab-mcp.pyz, dist/install.ps1 ({})".format(release["version"]))
    return []


# --------------------------------------------------------------------------- version

def version(new=None):
    with open(os.path.join(ROOT, "VERSION"), encoding="utf-8") as f:
        old = f.read().strip()
    if new and not re.match(r"^\d+\.\d+\.\d+$", new):
        return ["version: X.Y.Z, not " + new]
    bad = []
    for host, h in HOSTS.items():
        for rel in h["version"]:
            path = os.path.join(ROOT, "hosts", host, rel)
            with open(path, encoding="utf-8", newline="") as f:
                text = f.read()
            if old not in text:
                bad.append("{}/{} does not name {}".format(host, rel, old))
            elif new:
                with open(path, "w", encoding="utf-8", newline="") as f:
                    f.write(re.sub(r"(?<![\d.]){}(?![\d.])".format(re.escape(old)), new, text))
    if new and not bad:
        with open(os.path.join(ROOT, "VERSION"), "w", encoding="utf-8", newline="\n") as f:
            f.write(new + "\n")
    if not bad:
        print("version {}".format(new or old))
    return bad


def main(argv):
    flags = {a for a in argv if a.startswith("--")}
    args = [a for a in argv if not a.startswith("--")]
    command = args[0] if args else ""
    if command == "version":
        failed = version(args[1] if len(args) > 1 else None)
    elif command == "installer":
        failed = installer()
    elif command in ("stage", "build", "test", "package"):
        hosts = args[1:] or list(HOSTS)
        unknown = [h for h in hosts if h not in HOSTS]
        if unknown:
            print("unknown host {} (known: {})".format(", ".join(unknown), " ".join(HOSTS)))
            return 2
        failed = []
        for host in hosts:
            print("== {} {}".format(command, host), flush=True)
            if command == "stage":
                print(os.path.relpath(stage(host), ROOT))
            elif command == "build":
                failed += build(host)
            elif command == "test":
                failed += test(host, "--no-dotnet" not in flags, "--python-only" in flags)
            else:
                failed += package(host)
    else:
        print(__doc__)
        return 2
    if failed:
        print("\nFAILED\n  " + "\n  ".join(failed))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
