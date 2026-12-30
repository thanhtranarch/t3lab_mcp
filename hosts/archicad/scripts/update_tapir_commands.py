"""Write tests/tapir_commands.json: the command names of the Tapir versions the bridge is checked against.

    python scripts/update_tapir_commands.py                    the versions already in the file
    python scripts/update_tapir_commands.py 1.0.7 2.2.0 3.2.0  these tags of ENZYME-APD/tapir-archicad-automation

Reads docs/archicad-addon/command_definitions.js at each tag from GitHub. Run it by hand when a new Tapir is out, then
python -I tests/test_tapir_commands.py: CI reads the file only, so a Tapir release never turns it red. Keep 1.0.7 (the old
names) and 2.2.0 (the oldest with review before apply); the last one is the newest Tapir.
"""
import json
import os
import re
import sys
import urllib.request

OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "tests", "tapir_commands.json")
URL = "https://raw.githubusercontent.com/ENZYME-APD/tapir-archicad-automation/{}/docs/archicad-addon/command_definitions.js"


def names(text):
    """gCommands is a JS list of {"name": <group>, "commands": [{"name", "version", "description", ...}]}."""
    groups = json.loads(re.search(r"=\s*(\[.*\])\s*;?\s*$", text, re.S).group(1))
    return sorted({c["name"] for g in groups for c in g["commands"]})


def main():
    tags = sys.argv[1:]
    if not tags:
        with open(OUT, encoding="utf-8") as f:
            tags = list(json.load(f)["versions"])
    versions = {}
    for tag in tags:
        with urllib.request.urlopen(URL.format(tag), timeout=60) as r:
            versions[tag] = names(r.read().decode("utf-8"))
        print("Tapir {}: {} commands".format(tag, len(versions[tag])))
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        json.dump({"source": URL.format("<version>"), "versions": versions}, f, indent=1)
        f.write("\n")


if __name__ == "__main__":
    main()
