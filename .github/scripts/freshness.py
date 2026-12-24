# SPDX-License-Identifier: MIT
"""Was allein durch die Zeit veraltet: .NET-Laufzeit im letzten Build, Pakete mit bekannten Lücken, Build-Tabelle.

  python3 freshness.py runtime <Name> <sbom.json> <releases.json>   Laufzeit laut Stückliste gegen releases.json von .NET
  python3 freshness.py packages <liste.json>...                     Ausgabe von dotnet list package --vulnerable --format json
  python3 freshness.py builds <builds.json> [<JJJJ-MM-TT>]          Alter des jüngsten Eintrags (Vorgabe: heute)

Meldet nur Warnungen (::warning) und endet immer mit Exitcode 0: Eine neue Lücke, ein Netzfehler oder das Datum darf
keinen Push und kein Release aufhalten. „runtime“ schreibt sein Ergebnis auf stdout – „update“ (seitdem gab es ein
Sicherheitsupdate), „current“ oder „unknown“ (nicht feststellbar); alles andere geht nach stderr.
"""
import datetime
import json
import sys

RUNTIME_PACKS = ("Microsoft.NETCore.App.Runtime.", "Microsoft.WindowsDesktop.App.Runtime.")
MAX_TABLE_AGE = 40  # Tage: ein Patchzyklus (höchstens 35) und etwas Zeit für die Ergänzung


def log(text):
    print(text, file=sys.stderr)


def warn(text):
    # Workflow-Befehle sind einzeilig
    log("::warning::" + str(text).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A"))


def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def number(version):
    """10.0.16 → (10, 0, 16); Vorabversionen und anderes → None."""
    parts = version.split(".")
    return tuple(int(p) for p in parts) if len(parts) == 3 and all(p.isdigit() for p in parts) else None


def runtime(name, sbom, releases):
    packs = {number(c.get("version", "")) for c in load(sbom)["components"] if c.get("name", "").startswith(RUNTIME_PACKS)}
    packs.discard(None)
    if not packs:
        raise ValueError(f"{sbom} nennt kein Runtime-Paket")
    packed = min(packs)
    text = ".".join(map(str, packed))
    newer = []
    known = False
    for release in load(releases)["releases"]:
        version = number((release.get("runtime") or {}).get("version", ""))
        known |= version == packed
        if version and version[:2] == packed[:2] and version > packed:
            newer.append((version, release))
    if not known:
        raise ValueError(f"{releases} kennt die Laufzeit {text} nicht")
    fixes = sorted(((v, r) for v, r in newer if r.get("security")), key=lambda x: x[0])
    if fixes:
        latest = ".".join(map(str, max(newer, key=lambda x: x[0])[0]))
        listed = ", ".join(f"{'.'.join(map(str, v))} vom {r.get('release-date')} ({len(r.get('cve-list') or [])} CVE)" for v, r in fixes)
        warn(f"{name} enthält .NET {text}; Sicherheitsupdates seitdem: {listed}. Mit {latest} neu bauen; ein Patch-Release ist fällig (docs/development.md, Releases).")
        return "update"
    log(f"{name}: .NET {text}, kein neueres Sicherheitsupdate" + (f" ({len(newer)} neuere ohne)" if newer else ""))
    return "current"


def packages(files):
    found = {}
    projects = 0
    for file in files:
        data = load(file)
        if "projects" not in data:
            raise ValueError(f"{file}: {data.get('problems') or 'keine Projekte'}")
        for project in data["projects"]:
            projects += 1
            path = project["path"].replace("\\", "/").rsplit("/", 1)[-1]
            for framework in project.get("frameworks") or []:
                for package in (framework.get("topLevelPackages") or []) + (framework.get("transitivePackages") or []):
                    for v in package.get("vulnerabilities") or []:
                        key = (package["id"], package["resolvedVersion"], v.get("severity"), v.get("advisoryurl"))
                        found.setdefault(key, set()).add(path)
    if not projects:
        raise ValueError("keine Projekte in der Liste")
    for (package, version, severity, url), users in sorted(found.items(), key=str):
        warn(f"{package} {version}: bekannte Sicherheitslücke ({severity}) {url} – in {', '.join(sorted(users))}")
    log(f"{projects} Projekte geprüft, {len(found)} Treffer")


def builds(file, today):
    newest = max(r["date"] for b in load(file)["builds"] for r in b["releases"])
    age = (today - datetime.date.fromisoformat(newest)).days
    if age > MAX_TABLE_AGE:
        warn(f"Build-Tabelle: jüngster Eintrag vom {newest}, vor {age} Tagen. LIFE-02 ist auf aktuellen Rechnern bald nicht prüfbar – "
             "tools/update-builds/update-builds.py (docs/development.md, Monthly build table)")
    else:
        log(f"Build-Tabelle: jüngster Eintrag vom {newest}, vor {age} Tagen")


def main(args):
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    command, rest = args[0], args[1:]
    state = "unknown"
    try:
        if command == "runtime":
            state = runtime(*rest)
        elif command == "packages":
            packages(rest)
        elif command == "builds":
            builds(rest[0], datetime.date.fromisoformat(rest[1]) if len(rest) > 1 else datetime.date.today())
        else:
            raise ValueError(f"unbekannter Befehl {command}")
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
        warn(f"{command} {rest[0] if rest else ''}: nicht geprüft – {type(e).__name__}: {e}")
    if command == "runtime":
        print(state)


if __name__ == "__main__":
    main(sys.argv[1:])
