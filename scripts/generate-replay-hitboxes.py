"""Regenerate replay hitboxes from the same BossMod git revision as the encounter catalog."""
import argparse
import io
import json
import re
import subprocess
import tarfile
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ENUM = re.compile(r"\benum\s+(OID|AID)\s*:\s*uint\s*\{([^{}]*)\}", re.S)
ENTRY = re.compile(r"^[ \t]*(\w+)\s*=\s*(0x[\da-fA-F]+|\d+)[ \t]*,?[ \t]*(?://([^\n]*))?$", re.M)
RADIUS = re.compile(r"(?:^|,\s*)R(\d+(?:\.\d+)?)(?=\s*(?:,|$))")


def collect(checkout, revision):
    data = subprocess.check_output(["git", "-C", str(checkout), "archive", revision, "BossMod/Modules"])
    objects = defaultdict(set)
    aliases = defaultdict(set)
    duties = defaultdict(set)
    actions = []
    with tarfile.open(fileobj=io.BytesIO(data)) as archive:
        for item in archive:
            if not item.isfile() or not item.name.endswith(".cs"):
                continue
            source = archive.extractfile(item).read().decode("utf-8-sig").replace("\r\n", "\n")
            namespace = re.search(r"\bnamespace\s+([\w.]+)", source)
            if not namespace:
                continue
            scope = namespace[1]
            for info in re.findall(r"\[ModuleInfo\((.*?)\)\]", source, re.S):
                group = re.search(r"\bGroupID\s*=\s*(\d+)", info)
                if group and re.search(r"GroupType\s*=\s*BossModuleInfo\.GroupType\.CFC\b", info):
                    duties[scope].add(int(group[1]))
            for kind, body in ENUM.findall(source):
                for name, value, comment in ENTRY.findall(body):
                    ident = int(value, 0)
                    if kind == "OID":
                        aliases[scope, name].add(ident)
                        # Event objects and report-local synthetic IDs are not battle NPCs.
                        if 0 < ident <= 65535 and comment.strip():
                            match = RADIUS.search(comment.strip())
                            if match and len(re.findall(r"\bR\d", comment)) == 1:
                                objects[ident].add(float(match[1]))
                            elif re.search(r"\bR\d", comment):
                                objects[ident].add(None)
                    else:
                        caster = re.match(r"\s*(\w+)\s*->", comment)
                        actions.append((scope, ident, caster[1] if caster else None))

    radii = {oid: next(iter(values)) for oid, values in objects.items()
             if len(values) == 1 and None not in values and next(iter(values)) > 0}
    by_action = defaultdict(set)
    for scope, action, caster in actions:
        if len(duties[scope]) != 1:
            continue
        duty = next(iter(duties[scope]))
        ids = aliases.get((scope, caster), set())
        by_action[duty, action].update((radii.get(oid) for oid in ids) if ids else [None])

    cast_radii = defaultdict(dict)
    for (duty, action), values in sorted(by_action.items()):
        if len(values) == 1 and None not in values:
            cast_radii[duty][action] = next(iter(values))
    return dict(sorted(radii.items())), cast_radii


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bossmod_checkout", type=Path)
    args = parser.parse_args()
    catalog = (ROOT / "BetterDeaths/BossModUltimateCatalog.Generated.cs").read_text("utf-8")
    revision = re.search(r'SourceCommit = "(\w+)"', catalog)[1]
    objects, casts = collect(args.bossmod_checkout, revision)
    dest = ROOT / "BetterDeaths/ReplayHitboxes.json"
    # One duty per line keeps diffs and per-encounter lookups readable.
    with dest.open("w", encoding="utf-8", newline="\n") as out:
        out.write('{\n  "sourceCommit": ' + json.dumps(revision) + ',\n  "objects": {\n')
        rows = list(objects.items())
        out.write(",\n".join("    " + json.dumps(dict(rows[i:i+12]))[1:-1] for i in range(0, len(rows), 12)))
        out.write('\n  },\n  "casts": {\n')
        out.write(",\n".join(f'    "{duty}": ' + json.dumps(values) for duty, values in casts.items()))
        out.write("\n  }\n}\n")
    print(f"{len(objects)} object radii, {sum(map(len, casts.values()))} casts in {len(casts)} duties.")
