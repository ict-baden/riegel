#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Schreibt ein Nachweispaket mit einer veröffentlichten Riegel-Version (README.md in diesem Ordner).

Aufruf aus dem Wurzelordner des Repos:
  python tests/Riegel.Tests/Fixtures/evidence/make-pack.py <riegel-<version>-win-x64.exe>

Nur synthetische und anonymisierte Daten: ein abgewandelter synthetischer Export, ein synthetischer Domänencontroller,
die drei aufgezeichneten Runner und eine GPO-Baseline aus der Sicherheitsvorlage des Runners windows-2022. Arbeitet in
einem Wegwerfordner; der Datenordner von Riegel liegt auch dort (RIEGEL_DATA_DIR).
"""
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURES = os.path.dirname(HERE)
RUNNERS = ("windows-11-arm-admin", "windows-2022-admin", "windows-2025-admin")
APP = "C:\\Program Files\\Beispiel-HMI\\hmi.exe"
ALL_PORTS = '["tcp/3389","tcp/445","tcp/5985","tcp/5986"]'


def write_json(path, value):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(value, ensure_ascii=False, indent=2) + "\n")


def snapshots(folder):
    """HMI-NEU-01: Update neuer als die Build-Tabelle von 1.0.0 und ein Programm mit einer Freigabe für alle Ports."""
    with open(os.path.join(FIXTURES, "synthetic", "win11-24h2-workgroup-admin.snapshot.json"), encoding="utf-8") as f:
        d = json.load(f)
    d["machine"].update(hostName="HMI-NEU-01", ubr=9725, lastBootUtc="2026-10-27T06:30:00Z")
    d["collectedAtUtc"] = "2026-10-28T08:00:00Z"
    for item in d["items"]:
        if item["key"] == "api:firewall":
            item["value"]["rules"].append({
                "name": "Beispiel-HMI", "enabled": True, "direction": "in", "action": "allow", "protocol": 6, "localPorts": "*",
                "remoteAddresses": "*", "profiles": 7, "application": APP, "service": None})
        if item["key"].endswith("FirewallPolicy\\FirewallRules"):
            item["value"]["values"]["Beispiel-HMI-In"] = {
                "t": "sz", "v": "v2.31|Action=Allow|Active=TRUE|Dir=In|Protocol=6|App=" + APP + "|Name=Beispiel-HMI|"}
    write_json(os.path.join(folder, "HMI-NEU-01.snapshot.json"), d)
    shutil.copy(os.path.join(FIXTURES, "synthetic", "server2022-dc.snapshot.json"), folder)
    for name in RUNNERS:
        shutil.copy(os.path.join(FIXTURES, "recorded", name + ".snapshot.json"), folder)
    return sorted(os.path.join(folder, n) for n in os.listdir(folder))


def gpo(folder):
    """Sicherheitsvorlage von windows-2022, dazu Kennwortalter und Sperrdauer „unbegrenzt“ (-1)."""
    raw = os.path.join(FIXTURES, "recorded", "raw", "windows-2022")
    with open(os.path.join(raw, "secedit.inf"), "rb") as f:
        text = f.read().decode("utf-16")
    text = re.sub(r"MaximumPasswordAge = -?\d+", "MaximumPasswordAge = -1", text)
    text = re.sub(r"LockoutDuration = -?\d+", "LockoutDuration = -1", text)
    with open(os.path.join(folder, "GptTmpl.inf"), "wb") as f:
        f.write(b"\xff\xfe" + text.encode("utf-16-le"))
    shutil.copy(os.path.join(raw, "auditpol.csv"), os.path.join(folder, "audit.csv"))
    return folder


def registers(plant):
    with open(os.path.join(plant, "riegel-plant.json"), encoding="utf-8") as f:
        plant_id = json.load(f)["id"]

    def scope(*machines):
        return {"machines": list(machines), "groups": [], "allMachines": not machines}

    write_json(os.path.join(plant, "exceptions.json"), {"schema": "riegel.exceptions/1", "plantId": plant_id, "exceptions": [
        {"id": "EX-0001", "ruleId": "FW-11", "scope": scope("HMI-NEU-01"), "category": "vendorRequirement",
         "justification": "Der Hersteller der Bedienoberfläche verlangt eine Freigabe für das Programm.",
         "reference": "Herstellerdokument HD-4711", "acceptedValue": "*", "approval": {}, "createdOn": "2026-11-02"},
        {"id": "EX-0002", "ruleId": "FW-11", "scope": scope("RUNNER-2022"), "category": "technicalNecessity",
         "justification": "Fernwartung über diese Ports ist mit der Leittechnik abgestimmt.",
         "acceptedValue": ALL_PORTS, "approval": {}, "createdOn": "2026-11-02"}]})
    write_json(os.path.join(plant, "tailoring.json"), {"schema": "riegel.tailoring/1", "plantId": plant_id, "entries": [
        {"id": "TL-0001", "ruleId": "NET-03", "scope": scope("RUNNER-2022"),
         "reason": "Namensauflösung ist in dieser Rolle nicht Teil der Soll-Konfiguration.", "approval": {}, "createdOn": "2026-11-02"}]})
    write_json(os.path.join(plant, "measures.json"), {"schema": "riegel.measures/1", "plantId": plant_id, "measures": [
        {"id": "M-0001", "ruleId": "LIFE-02", "scope": scope(), "action": "Updates im Wartungsfenster einspielen",
         "ownerRole": "Anlagenverantwortlicher", "dueDate": "2026-12-01", "state": "planned", "createdOn": "2026-11-02"}]})


def main():
    exe = os.path.abspath(sys.argv[1])
    with tempfile.TemporaryDirectory() as work:
        env = dict(os.environ, RIEGEL_DATA_DIR=os.path.join(work, "data"), RIEGEL_LANGUAGE="de")

        def run(*args, ok=(0,)):
            r = subprocess.run([exe, *args], cwd=work, env=env, capture_output=True, text=True, encoding="utf-8")
            if r.returncode not in ok:
                sys.exit(f"{' '.join(args)}: Exitcode {r.returncode}\n{r.stdout}{r.stderr}")
            return r.stdout

        for name in ("in", "gpo", "out"):
            os.mkdir(os.path.join(work, name))
        version = run("--version").split()[1]
        run("plant", "init", "plant", "--name", "Testanlage")
        registers(os.path.join(work, "plant"))
        approved = ["--role", "Betriebsleitung", "--date", "2026-11-03", "--plant", "plant"]
        run("exceptions", "approve", "--ids", "EX-0001", "EX-0002", "--record", "CHG-0001", "--review-by", "2027-06-30", *approved)
        run("tailoring", "approve", "--ids", "TL-0001", "--record", "CHG-0002", "--review-by", "2027-06-30", *approved)
        run("baseline", "import", gpo(os.path.join(work, "gpo")), "--name", "Beispiel-GPO", "--plant", "plant")
        run("import", *snapshots(os.path.join(work, "in")), "--plant", "plant", ok=(0, 1, 2))
        run("report", "--plant", "plant", "--evidence", "--include-baseline-content", "--format", "csv", "--out", "out")
        packs = [n for n in os.listdir(os.path.join(work, "out")) if n.endswith(".zip")]
        print(run("verify", os.path.join("out", packs[0])))
        target = os.path.join(HERE, f"riegel-{version}.evidence.zip")
        shutil.copy(os.path.join(work, "out", packs[0]), target)
        print(target)


if __name__ == "__main__":
    main()
