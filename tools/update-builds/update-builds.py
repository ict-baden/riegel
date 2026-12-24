#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Ergänzt rules/lifecycle/builds.json aus den drei Release-Health-Seiten von Microsoft (monatlich nach dem Patchday).

Aufruf aus dem Wurzelordner des Repos (Python 3, nur Standardbibliothek):
  python tools/update-builds/update-builds.py              lädt die Seiten
  python tools/update-builds/update-builds.py <Ordner>     nimmt gespeicherte Seiten <Ordner>/<Name>.html

Liest die Tabellen „Version … (OS build N)“ und die Hotpatch-Kalender. Vorhandene Einträge ändert das Skript nie: Weicht
eine Seite von einem ab oder fehlt einer dort, bricht es ab – dann von Hand klären. Danach: Katalogversion und ReleasedCatalogues (docs/development.md, Releases).
"""
import datetime
import html
import json
import os
import re
import sys
import urllib.request

BASE = "https://learn.microsoft.com/en-us/windows/release-health/"
CLIENT10, CLIENT11, SERVER = "release-information", "windows11-release-information", "windows-server-release-info"
TABLE = os.path.join("rules", "lifecycle", "builds.json")
SINCE = "2024-10-01"  # älteres führt die Tabelle nicht (docs/rule-sources.md)


def clean(cell):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", " ", cell))).strip()


def rows(text):
    """(Build, UBR) → Eintrag aus allen Tabellen mit Spalte „Build“; Hotpatch-Zeilen stehen als „2026.12 B“."""
    found = {}
    for row in re.findall(r"<tr[^>]*>(.*?)</tr>", text, re.S):
        cells = [clean(c) for c in re.findall(r"<td[^>]*>(.*?)</td>", row, re.S)]
        kind = next((m.group(1) for c in cells if (m := re.fullmatch(r"\d{4}[-.]\d{2} (B|C|D|OOB)", c))), None)
        date = next((c for c in cells if re.fullmatch(r"\d{4}-\d{2}-\d{2}", c)), None)
        build = next((m for c in cells if (m := re.fullmatch(r"(\d{5})\.(\d{1,5})", c))), None)
        kb = next((c for c in cells if re.fullmatch(r"KB\d+", c)), None)
        if not (kind and date and build and kb) or date < SINCE:
            continue
        key = (int(build.group(1)), int(build.group(2)))
        value = {"ubr": key[1], "date": date, "kb": kb, "kind": kind}
        if found.setdefault(key, value) != value:
            sys.exit(f"{build.group(0)} steht mit zwei Angaben auf der Seite: {found[key]} und {value}")
    return found


def page(name, folder):
    if folder:
        with open(os.path.join(folder, name + ".html"), encoding="utf-8") as f:
            text = f.read()
    else:
        with urllib.request.urlopen(BASE + name, timeout=60) as r:
            text = r.read().decode("utf-8")
    dated = re.search(r'<meta name="ms\.date" content="(\d{4}-\d{2}-\d{2})', text)
    print(f"{name}: Stand {dated.group(1) if dated else 'unbekannt'}")
    result = rows(text)
    if not result:
        sys.exit(f"{name}: keine Build-Zeilen gefunden – Aufbau der Seite geändert?")
    return result


def main():
    folder = sys.argv[1] if len(sys.argv) > 1 else None
    pages = {name: page(name, folder) for name in (CLIENT10, CLIENT11, SERVER)}
    with open(TABLE, encoding="utf-8") as f:
        table = json.load(f)
    today = datetime.date.today().isoformat()
    added, newest = 0, ""
    for entry in table["builds"]:
        source = pages[entry["source"].rsplit("/", 1)[1]]
        known = {r["ubr"]: r for r in entry["releases"]}
        listed = {ubr: r for (build, ubr), r in source.items() if build == entry["build"]}
        for ubr, r in known.items():
            if "kb" in r and listed.get(ubr) != r:
                sys.exit(f"{entry['name']}: {r} steht jetzt anders auf der Seite: {listed.get(ubr)}")
        new = [r for ubr, r in listed.items() if ubr not in known]
        for r in sorted(new, key=lambda r: r["ubr"]):
            print(f"  {entry['build']}.{r['ubr']}  {r['date']}  {r['kb']}  {r['kind']}  ({entry['name']})")
        entry["releases"] = sorted(entry["releases"] + new, key=lambda r: r["ubr"])
        added += len(new)
        dates = [r["date"] for r in entry["releases"]]
        if dates != sorted(dates):
            sys.exit(f"{entry['name']}: höhere UBR mit älterem Datum – die Auswertung setzt eine gemeinsame Reihenfolge voraus")
        newest = max(newest, dates[-1])
    if not added:
        print(f"Nichts Neues, jüngster Eintrag vom {newest}")  # Tabelle unverändert: keine neue Katalogversion nötig
        return
    for entry in table["builds"]:
        entry["seen"] = today
    with open(TABLE, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(table, ensure_ascii=False, indent=2) + "\n")
    print(f"{added} neue Einträge, jüngster vom {newest}")


if __name__ == "__main__":
    main()
