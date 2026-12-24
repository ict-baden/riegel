[Riegel](../../../../README.md) › [Development](../../../../docs/development.md) › Evidence packs of released versions

# Evidence packs of released versions

Evidence packs written by the **released** programs, unchanged. They prove what `verify` of the current code says about a
pack of an earlier version ([Evidence pack › When the evaluation has changed](../../../../docs/evidence.md#when-the-evaluation-has-changed)).
`ReleasedPackTests` lists the results that may differ; every other difference is a change of the evaluation that nobody
recorded in `src/Riegel.Core/Evidence/EngineChanges.cs`.

| File | Written by |
|---|---|
| `riegel-1.0.0.evidence.zip` | `riegel-1.0.0-win-x64.exe` of the tag release v1.0.0 (checked against its `SHA256SUMS.txt`), 2026-12-24 |

## What is in them

[`make-pack.py`](make-pack.py) builds a throw-away plant "Testanlage" with the program given and packs it:

- `HMI-NEU-01`: the synthetic `win11-24h2-workgroup-admin` snapshot with an update newer than the build table of 1.0.0
  (26100.9725, collected 2026-10-28) and an inbound rule for one program on all ports;
- `DC-SRV22`: the synthetic domain controller (rules that exclude domain controllers name the catalogue in their details);
- `RUNNER-11-ARM`, `RUNNER-2022`, `RUNNER-2025`: the recorded, anonymised runner snapshots (elevated);
- a GPO baseline "Beispiel-GPO" from the security template and audit policy of the runner `windows-2022`, with unlimited
  password age and lockout duration, packed with its content;
- exceptions for FW-11 (any value, and the exact value 1.0.0 reported), a tailoring entry for NET-03 and an overdue
  measure for LIFE-02.

No data of real machines, customers or persons.

## After a release

Add a pack of the new version when its evaluation differs from the version before: download the program from the tag
release, check its checksum, run

```powershell
python tests/Riegel.Tests/Fixtures/evidence/make-pack.py <path to riegel-<version>-win-x64.exe>
```

and add the file to the table above and to `ReleasedPackTests`. Never write a pack again with an existing name: it must stay
what the released program wrote.
