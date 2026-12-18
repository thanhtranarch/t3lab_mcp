"""scripts/package.py: the loader is named after its build and PackageContents.xml names it (no build needed).

    python3 -I tests/test_package.py
"""
import os
import sys
import tempfile
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import package  # noqa: E402

failures = 0


def check(name, ok, detail=""):
    global failures
    print(("PASS " if ok else "FAIL ") + name + ("" if ok else "  " + repr(detail)))
    failures += 0 if ok else 1


with open(os.path.join(ROOT, "bundle", "PackageContents.xml"), encoding="utf-8") as f:
    xml = f.read()
loaders = {s: "T3LabCAD.Loader.{}.dll".format(c * 10) for s, c in zip(package.SERIES, "abc")}
out = package.package_contents(xml, loaders)
check("each series names its own build-named loader",
      all('ModuleName="./Contents/{}/{}"'.format(s, n) in out for s, n in loaders.items())
      and "T3LabCAD.Loader.dll" not in out, out)
try:
    package.package_contents(xml, dict(loaders, R27="T3LabCAD.Loader.x.dll"))
    check("a series PackageContents.xml does not name is refused", False)
except SystemExit:
    check("a series PackageContents.xml does not name is refused", True)

tmp = tempfile.mkdtemp()
a, b = os.path.join(tmp, "a.dll"), os.path.join(tmp, "b.dll")
for p, data in ((a, b"one"), (b, b"two")):
    with open(p, "wb") as f:
        f.write(data)
na, nb = package.loader_name(a), package.loader_name(b)
check("the name follows the build", na != nb and na == package.loader_name(a) and len(na) == len("T3LabCAD.Loader..dll") + 10, (na, nb))

# a full package from fake builds: every ModuleName is a file in the zip
real_root = package.ROOT
fake = os.path.join(tmp, "repo")
import shutil  # noqa: E402
for d in ("bundle", "bridge", "scripts", "src"):
    shutil.copytree(os.path.join(ROOT, d), os.path.join(fake, d), ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
for series in package.SERIES:
    for name in package.FILES:
        p = os.path.join(fake, "src", name[:-4], "bin", "Release", series, name)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "wb") as f:
            f.write((series + name).encode())
package.ROOT = fake
try:
    dest = package.build(os.path.join(tmp, "out.zip"))
finally:
    package.ROOT = real_root
with zipfile.ZipFile(dest) as z:
    names = set(z.namelist())
    pc = z.read("T3LabCAD.bundle/PackageContents.xml").decode("utf-8")
import re  # noqa: E402
modules = re.findall(r'ModuleName="\./(Contents/[^"]+)"', pc)
check("every ModuleName is in the zip", len(modules) == 3 and all("T3LabCAD.bundle/" + m in names for m in modules), (modules, sorted(names)))
check("no plain T3LabCAD.Loader.dll in the zip", not [n for n in names if n.endswith("/T3LabCAD.Loader.dll")], sorted(names))

print("{} failure(s)".format(failures))
sys.exit(1 if failures else 0)
