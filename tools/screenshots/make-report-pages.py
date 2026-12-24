#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Erzeugt die Beispielseiten der Berichte neu (docs/assets/reports), vor jedem Release (docs/development.md, Releases).

Aufruf aus dem Wurzelordner des Repos, nach „dotnet build src/Riegel -c Release“ unter Windows:
  python -m venv <Ordner>                                     außerhalb des Repos
  <Ordner>\\Scripts\\python -m pip install pypdfium2 pillow
  <Ordner>\\Scripts\\python tools/screenshots/make-report-pages.py

Ruft Riegel.exe --demo-report auf (nur die erfundene Demo-Anlage, eigener Datenordner im Temp-Ordner) und rendert die Seiten
aus docs/reports.md mit 90 dpi. Die Seiten findet es über die Lesezeichen des PDF, nicht über feste Seitenzahlen. Nie
PyMuPDF nehmen (AGPL).
"""
import glob
import os
import subprocess
import sys
import tempfile

import pypdfium2

EXE = os.path.join("src", "Riegel", "bin", "Release", "net10.0-windows", "Riegel.exe")
TARGET = os.path.join("docs", "assets", "reports")
DPI = 90

REPORT = "Riegel-Report_*_????-??-??.pdf"  # ohne die Berichte je Rechner („…_<Datum>_<Rechner>.pdf“)
# Bild → Sprache, Dokument, Lesezeichen (None = erste Seite)
PAGES = {
    "report-cover-en": ("en", REPORT, None),
    "report-summary-en": ("en", REPORT, "Management summary"),
    "report-registers-en": ("en", REPORT, "Exception register"),
    "report-signoff-en": ("en", REPORT, "Review and approval"),
    "report-appendix-en": ("en", REPORT, "Appendix A: machines in detail"),
    "summary-onepager-en": ("en", "Riegel-Summary_*.pdf", None),
    "target-config-en": ("en", "Riegel-Soll-Konfiguration_*.pdf", None),
    "approval-sheet-en": ("en", "Riegel-Ausnahmen-zur-Genehmigung_*.pdf", None),
    "collection-record-en": ("en", "Riegel-Erhebungsprotokoll_*.pdf", None),
    "report-cover-zh-Hans": ("zh-Hans", REPORT, None),
    "report-cover-de": ("de", REPORT, None),
}


def demo_report(work, language):
    folder = os.path.join(work, language)
    env = dict(os.environ, RIEGEL_LANGUAGE=language, RIEGEL_DATA_DIR=os.path.join(work, "data"))
    result = subprocess.run([os.path.abspath(EXE), "--demo-report", folder], env=env, capture_output=True, timeout=600)
    if result.returncode != 0:
        sys.exit(f"--demo-report ({language}) endet mit {result.returncode}: {result.stderr.decode('utf-8', 'replace')}")
    return folder


def page_index(document, bookmark):
    if bookmark is None:
        return 0
    for entry in document.get_toc():
        if entry.get_title() == bookmark:
            return entry.get_dest().get_index()
    sys.exit(f"Lesezeichen „{bookmark}“ fehlt im Bericht")


def main():
    if not os.path.exists(EXE):
        sys.exit(f"{EXE} fehlt: im Wurzelordner des Repos „dotnet build src/Riegel -c Release“ aufrufen")
    with tempfile.TemporaryDirectory(prefix="riegel-reports-") as work:
        folders = {language: demo_report(work, language) for language in sorted({p[0] for p in PAGES.values()})}
        for name, (language, pattern, bookmark) in PAGES.items():
            files = glob.glob(os.path.join(folders[language], pattern))
            if len(files) != 1:
                sys.exit(f"{pattern} ({language}): {len(files)} Dateien")
            with pypdfium2.PdfDocument(files[0]) as document:
                index = page_index(document, bookmark)
                image = document[index].render(scale=DPI / 72).to_pil().convert("RGB")
            # 256 Farben reichen für Text und Flächen und halten die Bilder klein
            image.quantize(256).save(os.path.join(TARGET, name + ".png"), optimize=True)
            print(f"{name}.png  Seite {index + 1}")


if __name__ == "__main__":
    main()
