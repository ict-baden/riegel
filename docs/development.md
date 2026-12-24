[Riegel](../README.md) › Development

# Development

**Contents:** [Requirements](#requirements) · [Build](#build) · [Test](#test) · [Never change this PC](#never-change-this-pc) ·
[Repository layout](#repository-layout) · [Architecture](#architecture) · [How the code was built](#how-the-code-was-built) ·
[Contracts and services](#contracts-and-services) · [Collector](#collector) ·
[Rules and generated documents](#rules-and-generated-documents) · [Changing the evaluation](#changing-the-evaluation) ·
[Demo, screenshots and report pages](#demo-screenshots-and-report-pages) · [Recorded fixtures](#recorded-fixtures) ·
[Continuous integration](#continuous-integration) · [Releases](#releases) · [Rules for this repository](#rules-for-this-repository)

## Requirements

- .NET SDK 10.0.100 or later in the 10.0 band (`global.json`, `rollForward: latestFeature`).
- Windows 10 1809 / Server 2019 or later for the whole solution (WPF, Windows platform, net35 collector). The
  platform-neutral part (`Riegel.Core`, `Riegel.Commands`, the Linux CLI and most tests) builds and runs on Linux.
- The net35 collector needs no installed .NET Framework 3.5 to build: the reference assemblies
  (`Microsoft.NETFramework.ReferenceAssemblies.net35`) and the compiler (`Microsoft.Net.Compilers.Toolset`) come from
  NuGet. To *run* it locally, .NET Framework 4.x (always present on Windows 10/11) is enough.

## Build

```powershell
dotnet build Riegel.sln                                   # everything, Debug
dotnet build Riegel.sln -c Release
dotnet run --project src/Riegel.Cli -f net10.0 -- --version
dotnet run --project src/Riegel.Cli -f net10.0 -- check --snapshot tests/Riegel.Tests/Fixtures/synthetic/win11-24h2-workgroup-admin.snapshot.json --format json
dotnet run --project src/Riegel -c Release -- --demo-report out/demo  # writes every document O1–O15 of the demo plant
```

On Linux:

```bash
dotnet build tests/Riegel.Tests -f net10.0
dotnet run --project src/Riegel.Cli -f net10.0 -- --version
```

Release packages are built only by the CI (see below); `out/` and `dist/` are ignored by git.

## Test

```powershell
dotnet test Riegel.sln                          # both target frameworks; Windows-only tests run only on Windows
dotnet test tests/Riegel.Tests -f net10.0       # the platform-neutral part, as in the Linux CI job
```

The test project targets `net10.0-windows` (everything, incl. the WPF app, the Windows platform and the
collector exe) and `net10.0` (no `Windows/` folder). Tests that need Windows use `[WindowsFact]`.

The infrastructure tests in `tests/Riegel.Tests/Infrastructure` guard the repository as a whole: third-party notices
against the shipped packages, version pins, localisation (every resx key in five languages, collector message tables),
schemas and fixtures, source scans (SPDX header, forbidden APIs, collector references and size), catalogue
invariants, service reachability, the placeholder grep and the mandatory files.

Test support for every package is in `tests/Riegel.Tests/TestSupport`:

| Helper | Use |
|---|---|
| `SnapshotBuilder` | builds snapshots in code: presets (`Windows11Workgroup`, `Windows10Ltsc2019`, `Server2022Member`, `Server2016`, `Windows7`, `DomainController`), registry, WMI, API, raw and parsed items, item status, coverage (full plan coverage by default) |
| `RuleBuilder` | builds catalogue rules in code |
| `FixedClock` | a `TimeProvider` with a fixed time (default 2026-10-18 09:00 UTC) |
| `TempPlant`, `TempFolder` | a throw-away plant folder or directory, deleted on dispose |
| `SampleSets` | the `SampleData` documents, runs and registers as theory data and as JSON |
| `SchemaValidator` | validates JSON text against the schema in `schemas/` that its `schema` field names (or a given one) |
| `PdfDom`, `PdfLayout` | read text, fonts and positions from generated PDFs (from Zutritt) |
| `RepoPaths` | the repository root and its folders (also the fixtures) |

`Riegel.Core.Samples.SampleData` provides deterministic report data (plant "Musterwerk – Linie 3", five machines,
registers, runs) for the PDF, Excel, evidence and app packages.

Synthetic fixtures are in `tests/Riegel.Tests/Fixtures/synthetic` (see the README there); recorded fixtures from the CI
runners in `Fixtures/recorded` ([Recorded fixtures](#recorded-fixtures)).

Gates that guard the evaluation:

- **Rule vectors** (`RuleVectors/`): every vector of the embedded catalogue and of the engine's own test catalogue
  (`TestRules/`, written by `generate-test-rules.py`) against the real engine, with the time base of
  [File formats › Test vectors](file-formats.md#test-vectors).
- **Mutation test** (`Mutation/`): every evidence item of every rule set to denied, not collected, truncated, error or
  missing must never give a pass – except proven absence listed in `Rules/{A,B,C}/when-missing-pass.txt` or a cited OS
  default (flagged *FromDefault*). A second pass checks precedence between configuration sources: in a `firstOf`, a
  registry part that is made unavailable must never be skipped so that a lower-ranked registry part carries a pass (a
  policy value would take precedence); a runtime part before a registry part may fall away as intended.
- **Oracle** (`Oracle/`): expected results of all 153 rules for a workstation snapshot written from research
  measurements; only the oracle's author or a reviewer changes `expected-results.json`, with the reason in the commit
  message. `Compare-LocalRecording.ps1` compares a local recording of your own PC (kept outside the repository).
- **Packs of released versions** (`Fixtures/evidence`, `ReleasedPackTests`): evidence packs written by released programs.
  Every result that comes out differently today must be declared as a change of the evaluation
  ([Changing the evaluation](#changing-the-evaluation)).
- **End to end** (`EndToEnd/`): the command line through import, documents, evidence pack, `verify` and
  `compare-snapshot`, and the demo plant with every output O1–O15.

## Never change this PC

Development and tests are **read-only** towards the machine they run on. Never run, in a test, a script or by hand
while working on Riegel:

- `secedit /configure`, `auditpol /set`, LGPO imports, `gpupdate`;
- registry writes under `HKLM` or `HKCU` (also not "just to set up a test");
- `Set-MpPreference`, firewall, service, Windows feature, BitLocker or user-rights changes;
- anything that raises a UAC prompt ("Als Administrator prüfen");
- installing the MSI (the install test runs only on the disposable CI runner);
- `check --this-pc --plant` against a real plant folder.

Running the collector or `Riegel.Cli.exe collect` on your own machine is allowed: they only read. Remediation is only
ever written to files and never applied.

## Repository layout

```
contracts/collection-plan.json   what the collector reads (the contract between collector and rules)
rules/                           catalogue.json, <PREFIX>.json, lifecycle/, capabilities/, data/  (embedded)
templates/                       exception and tailoring templates (embedded)
schemas/                         JSON schemas of every file format
src/Riegel.Core/                 platform-neutral logic; Model/ and Services/ are the contracts
src/Riegel.Commands/             command line (CommandApp.Run)
src/Riegel.Cli/                  console host Riegel.Cli.exe / riegel (net10.0 and net10.0-windows)
src/Riegel.Platform.Windows/     IPlatform on Windows; links ../Riegel.Collector/Collection/**
src/Riegel.Collector/            portable collector (net35)
src/Riegel/                      WPF app
tests/Riegel.Tests/              tests, TestSupport, Fixtures
tools/RuleTool                   rules-doc, verify-sources, coverage (developer tool, not shipped)
tools/SnapshotAnonymizer         anonymises runner recordings into fixtures
tools/collect-builtin            collect-builtin.cmd (built-in commands)
tools/readonly-proof             read-only proof (CI runners only)
tools/screenshots, tools/banner  documentation images
tools/update-builds              build table from the release health pages (monthly)
installer/                       MSI (WiX 5)
```

## Architecture

- **`Riegel.Core`** (`net10.0`, `CA1416` as an error): everything that decides – catalogue loader and validator
  (`Catalogue/`), facts (`Facts/`), the evaluator (`Evaluation/`), the snapshot reader and parsers (`Snapshots/`,
  `Parsing/`), value-source attribution (`Attribution/`), customer baselines (`Baselines/`), the plant folder, runs,
  registers, comparison, scoring and report data (`Plants/`, `Runs/`, `Registers/`, `Comparison/`, `Scoring/`,
  `ReportData/`), PDF (`Reports/Pdf/`, PDFsharp-MigraDoc 6.2.4), Excel and CSV (`Reports/Tabular/`, ClosedXML), the
  evidence pack (`Evidence/`) and remediation files (`Remediation/`). No process start, no network, no Windows API.
- **`Riegel.Commands`** (`net10.0`): every command of the command line, argument parsing, text and JSON output, exit
  codes. **`Riegel.Cli`** is its console host for Windows (`Riegel.Cli.exe`) and Linux (`riegel`).
- **`Riegel.Platform.Windows`**: `IPlatform` – collection of this machine through the linked collector code, the
  elevation hand-off, the shell, the collector bundle export.
- **`Riegel.Collector`** (net35): the portable collector; its collection code (`Collection/**`) compiles for net35 and
  `net10.0-windows` and reads only what `contracts/collection-plan.json` names.
- **`Riegel`** (WPF): the app; all logic it uses comes from the services, so an Avalonia or web front end stays
  possible.

Flow: snapshot (collector or bundle) → `ISnapshotReader` (limits, redaction, `parsed:*`) → `IFactsDeriver` →
`IEvaluator` (raw statuses) → `IRegisterService.Apply` (exceptions, tailoring, measures) → `IScoring` → run file →
`IRunComparer` (previous run, approved state, drift) → `IReportDataBuilder` → PDF, Excel, CSV, evidence pack,
remediation.

Reports and packs read **stored** runs. `IRunFreshness` tells whether a run still fits the registers, settings, baselines and
catalogue of its plant; the command line and the app ask it before they write a report, a summary or a pack. A new plant setting that
changes results belongs into `RunService.ContextFor` and into the cache key of `RunFreshnessChecker`.

## How the code was built

Release 0.1.0 was built in work packages that each owned their folders and were merged in the order scaffold →
parsing → engine → collector → rules-a → rules-b → rules-c → oracle → workflow → data-outputs → pdf → cli → app →
integration. The ownership table below still says who wrote what; after the integration every file can be changed
together with its tests.

| Package | Owns |
|---|---|
| scaffold | root files, `.github/**` (except `collector.yml`), `installer/**`, `schemas/**`, `contracts/**`, every project file, `src/Riegel.Core/{Model,Services,Samples,Settings,Localization,Diagnostics,About}/**`, `Resources/CommonStrings*`, the first version of every `<Area>Factory.cs`, the `RglCodes*` shells, `rules/catalogue.json`, `tests/Riegel.Tests/{TestSupport,Fixtures/synthetic,Infrastructure}/**`, icon assets, `docs/file-formats.md` |
| collector | `src/Riegel.Collector/**` and `src/Riegel.Platform.Windows/**` (except project files), `tools/{collect-builtin,readonly-proof,SnapshotAnonymizer}/**`, `.github/workflows/collector.yml`, `tests/Riegel.Tests/Windows/Collector/**`, `Fixtures/recorded/**` |
| parsing | `src/Riegel.Core/{Snapshots,Parsing,Attribution,Baselines}/**`, `Resources/ParsingStrings*` and their tests |
| engine | `src/Riegel.Core/{Catalogue,Evaluation,Facts}/**`, `Resources/EngineStrings*` and their tests |
| rules-a / rules-b / rules-c | their `rules/<PREFIX>.json` files, tables and `tests/Riegel.Tests/Rules/{A,B,C}/**`; rules-a also `templates/**` and `tools/RuleTool/**` |
| oracle | `tests/Riegel.Tests/Oracle/**` |
| workflow | `src/Riegel.Core/{Plants,Runs,Registers,Comparison,Scoring,ReportData}/**`, `Resources/WorkflowStrings*` |
| cli | `src/Riegel.Commands/**`, `src/Riegel.Cli/**` (except project files) |
| pdf | `src/Riegel.Core/Reports/Pdf/**`, `Resources/PdfStrings*` |
| data-outputs | `src/Riegel.Core/{Reports/Tabular,Evidence,Remediation}/**`, `Resources/DataOutputStrings*` |
| app | `src/Riegel/**` (except project file and icon assets), `tools/{screenshots,banner}/**` |
| integration | everything, after all packages |

## Contracts and services

The contract types (`src/Riegel.Core/Model/**`) and the service interfaces (`src/Riegel.Core/Services/Interfaces.cs`)
are documented in [file-formats.md](file-formats.md); a test keeps the type list there complete. Every service is
reachable through `RiegelServices.CreateDefault(IPlatform)` (or `RiegelServices.Create(IPlatform, TimeProvider)` with a
fixed clock); each area has a factory `public static I… Create(RiegelServices services)`
([Services and factories](file-formats.md#services-and-factories)). A change to a contract type, a file format or the
collection plan changes the schema in `schemas/`, `docs/file-formats.md` and, for the plan, the collector version and
its hash.

Public names packages build on: `Riegel.Commands.CommandApp.Run`, `Riegel.Core.Services.RiegelServices.CreateDefault`,
`Riegel.Tests.TestSupport.SnapshotBuilder`, `Riegel.Core.Samples.SampleData`.

## Collector

`Riegel.Collector.exe` targets .NET Framework 3.5 with `supportedRuntime` v4.0 then v2.0.50727, so the same exe runs
on Windows 7 SP1 to 11 and Server 2008 R2 to 2025 with whatever .NET Framework is installed.

- **Own version:** `src/Riegel.Collector/collector-version.txt`. The project ignores the CI version
  (`TreatAsLocalProperty`).
- **Deterministic build and hash lock:** the CI builds the collector twice and compares the SHA-256 with
  `src/Riegel.Collector/collector.sha256`; a different build fails the CI ("Sammler-Bytes geändert ohne
  Versionssprung"). After a change to the collector or the collection plan: raise `collector-version.txt` (once the
  version was released), build twice and set the new hash:

  ```powershell
  foreach ($d in 'a', 'b') { dotnet build src/Riegel.Collector/Riegel.Collector.csproj -c Release --no-incremental -o out/collector-$d }
  (Get-FileHash out/collector-a/Riegel.Collector.exe -Algorithm SHA256).Hash.ToLower()   # equal for a and b
  ```

  The bytes are the same on a development PC and on the runners (pinned compiler and reference assemblies,
  `Deterministic`, `PathMap`).
- **Shared code:** `Collection/**` is compiled into Riegel too. A change that must not wait for a new collector version goes
  under `#if NET` (Riegel only); it leaves the collector bytes as they are. Check the hash all the same.
- **Limits:** only 2.0-layer references, at most 150 KB, no network APIs, only the WMI methods in the plan's
  `allowedWmiMethods` (source-scan tests).
- Try it read-only: `src\Riegel.Collector\bin\Debug\net35\Riegel.Collector.exe --version`.

## Rules and generated documents

- **Rules** live in `rules/<PREFIX>.json` (one file per prefix), tables in `rules/lifecycle/`, `rules/capabilities/`,
  `rules/data/`; they are embedded into `Riegel.Core`. Every check rule needs a `verified` entry (ACSC, MSDOCS-CCBY,
  MSLEARN-FACT or DISA) and vectors for pass, fail, missing and not collected ([Rule sources](rule-sources.md)).
- `dotnet tools/RuleTool/bin/Release/net10.0/RuleTool.dll rules-doc` regenerates [docs/rules.md](rules.md); a test (also
  on Linux) fails when it is out of date. `RuleTool coverage` lists evidence keys the collection plan does not read
  (must be none); `RuleTool verify-sources <folder>` checks references against local copies of the sources.
- `RIEGEL_UPDATE_DOCS=1 dotnet test Riegel.sln -c Release --filter "FullyQualifiedName~DocsTests|FullyQualifiedName~ErrorCodesDocTests"`
  regenerates
  [docs/error-codes.md](error-codes.md) (from the `RglCodes*` classes) and the item list of
  [docs/collector-change-request.md](collector-change-request.md) (from the collection plan); without the variable the
  same tests fail when the pages are out of date.
- The engine's test catalogue: `python tests/Riegel.Tests/RuleVectors/TestRules/generate-test-rules.py .`.

## Changing the evaluation

`verify` re-evaluates packs of every earlier Riegel version with the current code. A change that gives any result another
status, actual value, source, evidence, reason or detail text for the same export and the same rule therefore needs an
entry in `src/Riegel.Core/Evidence/EngineChanges.cs`: the version that will first contain it (the base version in
`Directory.Build.props`) and the kind of check it affects – by check, not by rule ID, so that customer baselines are
covered. `verify` then reports `engineChanged` (exit code 1, not verified) instead of `mismatch` (exit code 2, the
finding for a changed pack). This includes changed wording of the detail texts in `EngineStrings` and changes to parsers
and to the reading of exports. `ReleasedPackTests` fails until the entry is there; add the affected results to its list,
and the change to the CHANGELOG. Entries of released versions stay.

## Demo, screenshots and report pages

- **Demo plant** "Musterwerk – Linie 3" (`src/Riegel/Demo`): twelve synthetic snapshots derived from the synthetic
  fixtures by `python src/Riegel/Demo/generate-demo.py .`, registers with roles only and fictitious references in
  `DemoData.cs`. It is built at start-up through the real services and evaluated with the real engine and the
  embedded catalogue (`Riegel.exe --demo`, `--screenshots`, `--demo-report`).
- **Screenshots and banner:** `tools/screenshots/make-assets.ps1` builds the app, renders every page and the two
  dialogs in light and dark (English, own data folder) into `docs/assets/screenshots`, and the banner from
  `tools/banner/banner.html` with the installed Chrome through `playwright-core` (`npm install` in `tools/banner`, or
  `NODE_PATH` pointing at an existing installation). `-Review` renders all five languages into a temporary folder and
  prints layout findings (`[layout]`: single-line texts that are cut off, and list column headers narrower than their
  title – list columns grow to their header in every language); `-SkipBanner` skips the banner. WPF needs an interactive desktop session.
- **Report pages:** `python tools/screenshots/make-report-pages.py` runs `Riegel.exe --demo-report` in English, German and
  Chinese and renders the pages of [Reports › Example pages](reports.md#example-pages) into `docs/assets/reports`. It needs a
  Release build and, in a virtual environment outside the repository, [pypdfium2](https://pypi.org/project/pypdfium2/)
  (licence BSD-3-Clause and Apache-2.0 plus the PDFium dependency licences, per its package metadata; never PyMuPDF, which
  is AGPL) and [Pillow](https://pypi.org/project/pillow/) (MIT-CMU). Neither is shipped.

## Recorded fixtures

`tests/Riegel.Tests/Fixtures/recorded` holds anonymised snapshots and raw exports of the three CI runners. To re-record
after a change to the collection plan: run the workflow `Collector` with `record=true`
(`gh workflow run collector.yml -f record=true`), download the artifact (`gh run download <run>`), review every file
for real data (host and user names, SIDs, GUIDs, addresses, vendor names) and replace the files. Never commit a
snapshot of a workstation or a customer machine; your own PC is compared only locally
(`tests/Riegel.Tests/Oracle/Compare-LocalRecording.ps1`).

## Continuous integration

`.github/workflows/build.yml` runs on pushes to `main`, tags `v*`, pull requests, nightly and by hand; changes only to
files that no test reads (issue templates, `CONTRIBUTING.md`, `SECURITY.md`, `SUPPORT.md`, images) start nothing.
`README.md`, `CHANGELOG.md`, `LICENSE` and `docs/*.md` start the linux job: tests check the release notes, the
versioned file names, the links and the licence line. The nightly full build still skips a `main` that changed only
documentation. In a pull request a newer push
cancels the running build (`concurrency`); on `main` and for tags builds are queued and always finish.

A first job **gate** decides how much a run builds, because Windows minutes count double:

- **Push to `main`, push to a pull request:** only linux.
- **Full build** (linux, windows, release-check): nightly when `main` has changed more than documentation since the
  last full build (the tag `latest`) or when .NET has published a security update of the runtime since then (below), tags `v*`, by hand (`gh workflow run build.yml --ref main`), a push whose last
  commit message contains `[voll]`, and pull requests with the label `voll-bauen` or with changes that Linux does not
  build or test (`FULL_PATHS` in the workflow: `.github/`, `installer/`, the app, the platform, the collector, the CLI,
  the Windows tests and the test project file, `tools/collect-builtin`, `tools/readonly-proof`, the collection plan
  `contracts/` (embedded in the collector: hash lock), `schemas/snapshot.schema.json`, the project files of Core and
  Commands (package updates: only the Windows test checks the notices of every package of the app), `notices/`,
  `.config/`, build settings, `global.json`, `Riegel.sln` and `THIRD-PARTY-NOTICES.txt`). On `main` a full build
  updates `latest`.
- **Other labels** start no build: a pull request event for a label other than `voll-bauen` stops at gate, in its own
  concurrency group, so it never cancels a real run.

`FULL_PATHS` applies to pull requests only. A push to `main` builds only linux; the nightly or a tag build catches up
with the Windows-only tests (for example `docs/error-codes.md` for the app, collector and platform codes, the notices of
every package of the app, the demo report). When a commit changes such things, put `[voll]` in its message or run the
whole solution locally on Windows (`dotnet test Riegel.sln`) before pushing.

- **Nightly, also without new commits:** things that go out of date on their own. *gate* reads the runtime version from the SBOM
  of `latest` and compares it with Microsoft's `releases.json`; a newer security release starts a full build. The job
  **freshness** lists packages with known vulnerabilities (`dotnet list package --vulnerable --include-transitive`, all
  projects except the installer) and the age of the [build table](#monthly-build-table). Both only warn in the run
  (`.github/scripts/freshness.py`, `NightlyChecksTests`); a network error is a warning too, never a red run.
- **linux:** build and test `tests/Riegel.Tests -f net10.0` (with RuleTool), with free fonts for the PDF tests
  (DejaVu, Liberation, Noto CJK for the CFF test, WenQuanYi Micro Hei for Chinese); publish `riegel` for linux-x64 and
  let it run `--version`, `check` (also `--brief`) on synthetic fixtures, a plant with `import`, `status` (one line, plant
  folder unchanged), `report --evidence` and `verify`, which must reproduce; then the same file in a `debian:12-slim` container
  (`.github/scripts/linux-minimal-smoke.sh`): without OpenSSL and ICU it must end with `RGL-0018` and exit code 3 (not
  134), with the packages from [Installation › Linux packages](installation.md#linux-packages) `check`, `report` and
  `verify` must work.
- **windows** (after linux): build and test the whole solution; build the collector twice and check the hash lock
  (`collector.sha256` must hold the lower-case SHA-256 of the build – there is no "unset"), and that a collector version
  already published under a tag `v*` (pre-releases included) still has the hash it was published with – otherwise
  raise `collector-version.txt`;
  publish the app (framework, self-contained, single file), `Riegel.Cli.exe`, `riegel-win-x64.exe` and the Linux CLIs
  (cross-published); pack the collector reproducibly; read-only proof (before the MSI test, which wakes services and
  the installer); MSI build and an install/uninstall test on the runner, also as an update from `latest` and from the
  newest tag release (a tag build that finds neither warns that no update was tested); AppLocker data; demo report with every
  document O1–O15; SBOM; checksums; releases. A tag build creates its release only with exactly the eleven versioned
  files; its notes name the collector version and SHA-256 and "Collector unchanged since <tag>" when older tags had the
  same collector bytes.
- **release-check** (after windows, on full builds of `main` and tags): downloads the release just published (`latest` or
  the tag) and checks on Linux that it has exactly the eleven files, that `SHA256SUMS.txt` has LF line endings, lists
  every other file and passes `sha256sum -c`, that the collector ZIP's inner `SHA256SUMS.txt` passes, and that
  `riegel-linux-x64` starts (with the tag's version).
- **Collector** (`collector.yml`, on changes to the collector, the platform, the built-in commands, the proof, the
  anonymiser, the plan or the snapshot schema): on `windows-2022`, `windows-2025` and `windows-11-arm`, build twice and
  check the hash lock against `collector.sha256` (all three runners build the same bytes), run elevated and as a Basic
  User, compare the item sets of net35 and `Riegel.Cli.exe collect`, validate against the schema, run the read-only
  proof for `collector`, `--deep`, `--minimal`, `Riegel.Cli.exe collect` and `collect-builtin.cmd`, and record V1–V4,
  V7 and V8. The run as a Basic User must end with exit code 1 and an export; if it does not, the remaining steps still
  run and the job fails at the end. Windows minutes count double: push sparingly.

Signing steps run only when the organisation variable `SIGNING_ACCOUNT` is set (and not for pull requests); build
provenance only for a public repository. A tag for a final release (no `-` in the tag name) therefore stops at once
while the repository is private, because its release could never get provenance afterwards (a new build has different
bytes); pre-release tags (`v1.0.0-rc1`) may be built from a private repository.

Releases never depend on artifacts (the organisation's artifact storage may be full): the Windows job publishes
`dist/` directly. Artifact uploads are tiny, kept for at most 7 days (less when the retention set in the repository is shorter)
and never fail the build. On `main` the rolling release
[`latest`](https://github.com/ict-baden/riegel/releases/tag/latest) is replaced with exactly these files:
`Riegel-x64.msi`, `Riegel.exe`, `Riegel-win-x64-framework.zip`, `riegel-win-x64.exe`, `riegel-linux-x64`,
`riegel-linux-arm64`, `Riegel-Collector.zip`, `Riegel-Collector-allowlist.zip`, `Riegel-Collector-ReadOnlyProof.txt`,
`Riegel-sbom.cdx.json`, `SHA256SUMS.txt`. A tag `v*` creates a versioned release.

## Releases

0. **Before the first final release from a public repository** (once, in this order): make the repository public (or
   create the new one with a clean history); turn on private vulnerability reporting
   (`gh api -X PUT repos/ict-baden/riegel/private-vulnerability-reporting`) and check it:
   `gh api repos/ict-baden/riegel/private-vulnerability-reporting` must return `{"enabled":true}`, and
   `https://github.com/ict-baden/riegel/security/advisories/new` must open for another account; set the secrets and the
   variable `SIGNING_ACCOUNT` in that repository. If the repository gets another name, change the links in
   `SECURITY.md`, `.github/ISSUE_TEMPLATE/config.yml` and `AppInfo.RepositoryUrl`. Only then run step 2 and tag: a
   final tag in a private repository stops at once (no build provenance), and step 2 on the public repository shows in
   its log that the step "Herkunftsnachweis" ran. A new repository has no `latest` and no tag releases, so the MSI test
   of the first tag cannot test an update from the MSIs handed out before: install the last `Riegel-0.1.x-x64.msi` and
   then the new MSI once by hand on a throwaway VM (files, file version, one entry in *Programs and Features*,
   `Riegel.Cli.exe --version`), and keep that old MSI.
1. `CHANGELOG.md`: rename "Unveröffentlicht" to `## [x.y.z] – <date>` and end the section with `### English` – that
   part (with `####` subheadings) is the text of the GitHub release, written by `.github/scripts/release-notes.ps1`
   together with the collector hash and the file list; the tag build stops before building if it is missing.
   `Directory.Build.props` `<Version>`; the collector version and hash when the collector changes; versioned file
   names in README and docs examples (`ReleaseNotesTests` checks them against the newest section). The catalogue
   version is not a release step: it changes with every change to the catalogue (below).
   Then commit, build Release and make the pictures again, as they show version, commit and catalogue:
   `tools/screenshots/make-report-pages.py` and, in a signed-in Windows session, `tools/screenshots/make-assets.ps1`
   ([above](#demo-screenshots-and-report-pages)). Look at every new picture, set version and catalogue in
   [Reports › Example pages](reports.md#example-pages) (`ReleaseNotesTests` checks the text, not the pictures) and commit them.
2. Push `main` with `[voll]` in the commit message (or start the build by hand), wait for a green build (it updates
   `latest`; release-check verifies it), check the asset list. Push the tag only afterwards, not together with `main`:
   the tag build tests the MSI as an update from this `latest`.
3. `git tag vX.Y.Z && git push origin vX.Y.Z`: the tag build creates the release with the versioned file names, and
   release-check verifies it.
4. **Right after the tag, raise `<Version>` in `Directory.Build.props`** to the next planned version (for example
   0.1.1 → 0.1.2); `CHANGELOG.md` keeps an empty "Unveröffentlicht" section on top. Otherwise every following `main` build is
   `X.Y.Z-ci.<run>`, which sorts *before* the tag `X.Y.Z` (SemVer), and its MSI `X.Y.Z.<run>` is not seen as a
   downgrade when the tag's MSI is installed over it (Windows Installer compares three fields).
5. Check the published release: the notes are the English part of the changelog section and name the collector
   version and SHA-256; it has the eleven files with `SHA256SUMS.txt` and the SBOM (release-check); `THIRD-PARTY-NOTICES.txt`
   lists every shipped package; the build provenance verifies (`gh attestation verify <file> --repo ict-baden/riegel`);
   once signing is set up, `Get-AuthenticodeSignature` shows `Valid` for the programs and the MSI.

### Security updates of the .NET runtime

The self-contained programs carry the .NET runtime. When Microsoft publishes a security update of it (usually on Patch
Tuesday), **the released versions keep the old runtime until there is a patch release**: raise the `System.*` packages, take
the notices from the matching tag (`notices/README.md`; `ThirdPartyNoticesTests` and the publish step check them), name
the runtime version in the CHANGELOG and release. The nightly run warns when the newest release or `latest` contains a runtime
older than the newest security update. The full build it starts replaces only `latest`; it fails at the publish step while the
notices in the repository are not those of the new runtime.

### Repository settings

The workflows and the release process rely on settings that are not in the repository. Check them after creating or
transferring the repository (read-only: `gh api repos/ict-baden/riegel`, `…/rulesets`,
`…/actions/permissions/artifact-and-log-retention`, `…/vulnerability-alerts`):

- **Private vulnerability reporting** on (step 0 above) and **Dependabot alerts and security updates** on: Dependabot's
  version updates in `.github/dependabot.yml` do not report known vulnerabilities on their own.
- **A ruleset for the tags `v*`** that forbids update and deletion: `release-notes.ps1` and the hash lock of the
  collector read the published hashes from these tags. It must not cover `latest`, which moves with every full build.
- **Retention of logs and artifacts** long enough to look at a failed nightly run some weeks later (90 days is the maximum
  for a public repository).
- **Immutable releases stay off:** they would freeze `latest`.

### Monthly build table

LIFE-02 compares the installed update with `rules/lifecycle/builds.json`. A machine updated after the last entry of the
table can only be called current for `updateMaxDays` (35) after that entry; then the rule is not checkable for everybody
who is up to date. So, every month after Patch Tuesday (second Tuesday) and once the release health pages list it:

1. `python tools/update-builds/update-builds.py` – reads the three Microsoft pages and adds the new updates (also
   out-of-band and hotpatch). It never changes an existing entry and stops when a page contradicts one.
2. New `version` and `releasedOn` in `rules/catalogue.json`, the new line in `ReleasedCatalogues.cs` (`CatalogueLockTests`
   prints it), the version in `README.md`, and [docs/rules.md](rules.md) again with `RuleTool rules-doc`.
3. An entry in `CHANGELOG.md` and a patch release.

The linux job of the CI warns when the newest entry is older than 40 days. It is only a warning: time passing must not
block a release.

**Catalogue versions.** Every change to the catalogue (rules, tables, the header) that reaches `main` is released
through `latest`. It therefore needs a new `version` (`YYYY.MM`, or `YYYY.MM.N` for a further change in the same month)
and `releasedOn` in `rules/catalogue.json`, and a new line with the canonical SHA-256 in
`src/Riegel.Core/Catalogue/ReleasedCatalogues.cs`; `CatalogueLockTests` fails until both are done and prints the hash.
Never change or remove a line once it is on `main`: `verify` checks packs written by earlier Riegel versions against
these hashes (a known version with another hash is `RGL-0572`, an unknown version is "not verified", exit code 1).

## Rules for this repository

- Commit messages in German; code comments German; README and `docs/` English; `CLAUDE.md` German.
- Every `.cs` file starts with `// SPDX-License-Identifier: MIT`.
- UI texts only in `.resx` (en, de, es, fr, zh-Hans). es, fr and zh-Hans files start with the comment "Maschinell
  vorübersetzt – TODO-übersetzen …" until a native speaker has reviewed them; especially uncertain entries carry the
  comment `TODO-übersetzen` in all three (`TranslationMarkingTests`). Rule texts in the
  catalogue (en, de); collector texts in `messages.<lang>.txt`.
- No person names or GitHub handles anywhere, also not in demo data, fixtures or screenshots.
- Dependencies only with permissive licences, pinned exactly, listed in `THIRD-PARTY-NOTICES.txt`; see the licence
  pins in `CLAUDE.md` and `.github/dependabot.yml`. Dependabot also never proposes the collector's build packages
  (`Microsoft.Net.Compilers.Toolset`, `Microsoft.NETFramework.ReferenceAssemblies.net35`: a new compiler changes the
  collector's bytes, so update them only together with a new collector version, hash and recorded fixtures) nor major
  updates of `System.*` and `Microsoft.Extensions.*` packages (they follow the .NET major version, `net10.0`).
- Comments in source code, tests and CI cite sections of the internal specification (`spec x.y`) and the internal
  ICT Baden guidelines (`Richtlinie NN`, `richtlinien/NN`); neither is public. Everything needed to build, test and
  contribute is in `CONTRIBUTING.md` and `docs/`.
- No CIS, BSI SiSyPHuS or IT-Grundschutz content; no Microsoft Security Baseline files or values.
