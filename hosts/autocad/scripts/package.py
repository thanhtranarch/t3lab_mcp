"""Assemble the T3LabCAD release: dist/T3LabCAD.zip

    python scripts/package.py            # after building R24, R25 and R26 (see README)

Zip layout, read by install.ps1 and by T3Lab's MCP Control (Connect installs it; nothing else may sit at the top):
    T3LabCAD.bundle/PackageContents.xml
    T3LabCAD.bundle/Contents/<R24|R25|R26>/T3LabCAD.Loader.<build>.dll, T3LabCAD.Core.dll
    T3LabCAD/bridge.py, T3LabCAD/t3lab_agent_bar.py, T3LabCAD/t3lab_mcp_settings.py, T3LabCAD/t3lab_update.py, T3LabCAD/tools_snapshot.json, T3LabCAD/t3lab-host.json, T3LabCAD/register_mcp.py (MCP Connection)
    manifest.json   {"name", "version", "series": {...}, "bundle", "bridge"}

The loader is named after its build (<build> = first 10 hex of its SHA-256) and PackageContents.xml names that
file. AutoCAD keeps the loader it started with locked, so an update never has to overwrite it: the Update button
(even an older one) copies the new file next to it and the next AutoCAD start loads the new one. t3lab_update.py
removes the loaders PackageContents.xml no longer names once AutoCAD lets go of them.

Standard library only.
"""
import hashlib
import json
import os
import re
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SERIES = {
    "R24": "AutoCAD / Civil 3D 2022-2024 (.NET Framework 4.8)",
    "R25": "AutoCAD / Civil 3D 2025-2026 (.NET 8)",
    "R26": "AutoCAD / Civil 3D 2027 (.NET 10)",
}
FILES = ("T3LabCAD.Loader.dll", "T3LabCAD.Core.dll")
LOADER = "T3LabCAD.Loader.dll"
MODULE = re.compile(r'(ModuleName="\./Contents/)(R\d+)(/)T3LabCAD\.Loader\.dll(")')


def version():
    with open(os.path.join(ROOT, "src", "Directory.Build.props"), encoding="utf-8") as f:
        return re.search(r"<Version>([^<]+)</Version>", f.read()).group(1)


def loader_name(path):
    """T3LabCAD.Loader.<first 10 hex of the file's SHA-256>.dll"""
    with open(path, "rb") as f:
        return "T3LabCAD.Loader.{}.dll".format(hashlib.sha256(f.read()).hexdigest()[:10])


def package_contents(xml, loaders):
    """PackageContents.xml with each series' ModuleName pointing at its build-named loader."""
    seen = []

    def swap(m):
        seen.append(m.group(2))
        return m.group(1) + m.group(2) + m.group(3) + loaders[m.group(2)] + m.group(4)
    out = MODULE.sub(swap, xml)
    if sorted(seen) != sorted(loaders):
        raise SystemExit("PackageContents.xml must name ./Contents/<series>/T3LabCAD.Loader.dll once for each of "
                         + ", ".join(sorted(loaders)) + " (found: " + ", ".join(seen) + ")")
    return out


def entries(configuration="Release"):
    """[(source path, path in the zip)]; raises when a series was not built."""
    out = [(os.path.join(ROOT, "bundle", "PackageContents.xml"), "T3LabCAD.bundle/PackageContents.xml")]
    missing = []
    for series in SERIES:
        for name in FILES:
            project = name[:-4]
            src = os.path.join(ROOT, "src", project, "bin", configuration, series, name)
            if not os.path.isfile(src):
                missing.append(src)
            arc = loader_name(src) if name == LOADER and os.path.isfile(src) else name
            out.append((src, "T3LabCAD.bundle/Contents/{}/{}".format(series, arc)))
    if missing:
        raise SystemExit("Not built:\n  " + "\n  ".join(missing))
    out.append((os.path.join(ROOT, "bridge", "t3lab_cad_bridge.py"), "T3LabCAD/bridge.py"))
    out.append((os.path.join(ROOT, "bridge", "t3lab_agent_bar.py"), "T3LabCAD/t3lab_agent_bar.py"))     # bridge.py bar
    out.append((os.path.join(ROOT, "bridge", "t3lab_mcp_settings.py"), "T3LabCAD/t3lab_mcp_settings.py"))   # MCP Connection
    out.append((os.path.join(ROOT, "bridge", "t3lab_update.py"), "T3LabCAD/t3lab_update.py"))   # Update
    out.append((os.path.join(ROOT, "scripts", "register_mcp.py"), "T3LabCAD/register_mcp.py"))   # MCP Connection (Connect all) runs it
    snapshot = os.path.join(ROOT, "bridge", "tools_snapshot.json")
    if os.path.isfile(snapshot):
        out.append((snapshot, "T3LabCAD/tools_snapshot.json"))
    out.append((os.path.join(ROOT, "bridge", "t3lab-host.json"), "T3LabCAD/t3lab-host.json"))   # host descriptor (T3Lab Harness)
    return out


def build(dest=None):
    dest = dest or os.path.join(ROOT, "dist", "T3LabCAD.zip")
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    manifest = {"name": "T3LabCAD", "version": version(), "series": SERIES,
                "bundle": "T3LabCAD.bundle", "bridge": "T3LabCAD/bridge.py"}
    files = entries()
    # T3Lab (pyRevit) MCP Control's Connect installs this zip and refuses any other top-level entry
    # (t3lab-revit-api Services/addin_installer.py _safe_members)
    stray = [arc for _, arc in files if not arc.startswith(("T3LabCAD.bundle/", "T3LabCAD/"))]
    if stray:
        raise SystemExit("Only T3LabCAD.bundle/, T3LabCAD/ and manifest.json may be at the top of the zip: " + ", ".join(stray))
    loaders = {arc.split("/")[2]: arc.split("/")[3] for _, arc in files
               if arc.startswith("T3LabCAD.bundle/Contents/") and arc.split("/")[3].startswith("T3LabCAD.Loader.")}
    xml_src = files[0][0]
    with open(xml_src, encoding="utf-8") as f:
        xml = package_contents(f.read(), loaders)
    with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED) as z:
        for src, arc in files:
            if arc == "T3LabCAD.bundle/PackageContents.xml":
                z.writestr(arc, xml)
            else:
                z.write(src, arc)
        z.writestr("manifest.json", json.dumps(manifest, indent=2))
    return dest


if __name__ == "__main__":
    path = build(sys.argv[1] if len(sys.argv) > 1 else None)
    print("{} ({} bytes)".format(path, os.path.getsize(path)))
