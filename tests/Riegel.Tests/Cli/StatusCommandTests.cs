// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Nodes;
using Riegel.Commands;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Cli;

/// <summary>
/// <c>status</c>: Eine Anlage ohne neuen Export meldete dauerhaft OK. Ausnahme abgelaufen, Maßnahme überfällig, Export zwei
/// Monate alt – <c>import --brief</c> schrieb „RIEGEL OK - no new exports“ und endete mit 0.
/// </summary>
public sealed class StatusCommandTests
{
    private const string Hmi = "HMI-LTSC19", Office = "W11-WG-01"; // erfasst am 16. und 15. Oktober 2026

    private sealed class Rig : IDisposable
    {
        private readonly UiCulture _culture;
        private int _count;

        public Rig(string language = "en", string name = "Linie 7")
        {
            _culture = new UiCulture(language);
            Plant = NewPlant(name);
            Import(Plant, Office, Hmi);
        }

        public TempFolder Temp { get; } = new();

        /// <summary>18. Oktober 2026, zwei Tage nach dem letzten Export.</summary>
        public FixedClock Clock { get; } = new();

        public string Plant { get; }

        public string NewPlant(string name)
        {
            var folder = Path.Combine(Temp.Path, "anlage" + _count++);
            Assert.Equal(0, Run("plant", "init", folder, "--name", name).Exit);
            return folder;
        }

        public static string Export(string host) => RepoPaths.Synthetic(host == Hmi ? "win10-ltsc2019-hmi" : "win11-24h2-workgroup-admin");

        public void Import(string plant, params string[] hosts) => Assert.InRange(Run(["import", .. hosts.Select(Export), "--plant", plant]).Exit, 0, 2);

        public CliResult Run(params string[] args) => Cli.Run(Cli.Services(clock: Clock), args);

        public CliResult Status(params string[] options) => Run(["status", "--plant", Plant, .. options]);

        public JsonElement Json(params string[] options) => Status([.. options, "--format", "json"]).Json().GetProperty("plants")[0];

        public void Later(DateTime day) => Clock.Advance(new DateTimeOffset(day, TimeSpan.Zero) - Clock.Now + TimeSpan.FromHours(6));

        public Run Latest(string host) => RiegelJson.ReadFile<Run>(Directory.GetFiles(Path.Combine(Plant, "runs", host)).Order(StringComparer.Ordinal).Last(), 1 << 24);

        /// <summary>Offene Befunde, die beide Rechner mit demselben Istwert haben, damit ein Eintrag für die ganze Anlage passt.</summary>
        public List<RuleResult> Findings()
        {
            var office = Latest(Office).Results.Where(r => r.Status == ResultStatus.Fail).ToDictionary(r => r.RuleId, r => r.Actual);
            return [.. Latest(Hmi).Results.Where(r => r.Status == ResultStatus.Fail && r.Actual is not null && office.TryGetValue(r.RuleId, out var a) && a == r.Actual)];
        }

        public void Registers(IEnumerable<ExceptionEntry>? exceptions = null, IEnumerable<TailoringEntry>? tailoring = null, IEnumerable<MeasureEntry>? measures = null)
        {
            var set = Set(exceptions, tailoring, measures, JsonNode.Parse(File.ReadAllText(Path.Combine(Plant, "riegel-plant.json")))!["id"]!.GetValue<string>());
            RiegelJson.WriteFile(Path.Combine(Plant, "exceptions.json"), set.Exceptions);
            RiegelJson.WriteFile(Path.Combine(Plant, "tailoring.json"), set.Tailoring);
            RiegelJson.WriteFile(Path.Combine(Plant, "measures.json"), set.Measures);
        }

        /// <summary>
        /// EX-0005 für die ganze Anlage (Prüftermin 1. Dezember) und M-0001 für die HMI (fällig 30. November), beides mit dem
        /// letzten Import ausgewertet; dann ist es Heiligabend.
        /// </summary>
        public (string Excepted, string Planned) DueAtChristmas()
        {
            var findings = Findings();
            var (excepted, planned) = (findings[0], findings[1]);
            Registers([Exception("EX-0005", excepted.RuleId, All, excepted.Actual).Approve(reviewBy: new(2026, 12, 1))],
                measures: [Measure("M-0001", planned.RuleId, Machines(Hmi), new(2026, 11, 30))]);
            Assert.InRange(Run("import", Path.Combine(Plant, "snapshots"), "--plant", Plant, "--reevaluate").Exit, 0, 2);
            Later(new(2026, 12, 24));
            return (excepted.RuleId, planned.RuleId);
        }

        public Dictionary<string, string> Files() => Directory.GetFiles(Temp.Path, "*", SearchOption.AllDirectories).ToDictionary(f => f, Hashes.Sha256File);

        public void Dispose()
        {
            Temp.Dispose();
            _culture.Dispose();
        }
    }

    private static string[] Lines(string text) => text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Faelliges_ohne_neuen_Export_ergibt_Exitcode_1_und_nennt_die_Eintraege()
    {
        using var rig = new Rig();
        Assert.Equal(0, rig.Status().Exit); // zwei Tage alt, nichts fällig
        var (excepted, planned) = rig.DueAtChristmas();

        // Der Fall aus der Praxis: Die geplante Aufgabe importiert den Ordner wieder und meldet OK
        var import = rig.Run("import", Rig.Export(Hmi), Rig.Export(Office), "--plant", rig.Plant, "--brief");
        Assert.Equal(0, import.Exit);
        Assert.StartsWith("RIEGEL OK", import.Out, StringComparison.Ordinal);

        var status = rig.Status();
        Assert.Equal(1, status.Exit);
        Assert.Equal("", status.Err);
        Assert.Equal(
        [
            $"Linie 7 ({rig.Plant})",
            "  2 machines, oldest snapshot of 10/15/2026 (W11-WG-01)",
            "  Exceptions: 0 expiring, 1 expired, 0 pending · measures overdue: 1",
            "  1 exception expired",
            $"    EX-0005  {excepted}  HMI-LTSC19, W11-WG-01  review by 12/1/2026",
            "  1 measure overdue",
            $"    M-0001  {planned}  HMI-LTSC19  due 11/30/2026",
            "  2 snapshots stale",
            "    W11-WG-01  70 days old, collected 10/15/2026",
            "    HMI-LTSC19  69 days old, collected 10/16/2026",
            "  Result: WARNING (exit code 1) – expired, overdue, stale",
            "Critical none; warning expired,expiring,pending,overdue,incomplete,stale,clock",
        ], Lines(status.Out));

        Assert.Equal(2, rig.Status("--critical", "expired").Exit);
        Assert.Equal(0, rig.Status("--warning", "none").Exit);
        Assert.Equal(0, rig.Status("--warning", "expiring").Exit);
        Assert.Equal(3, rig.Run("status", "--plant", rig.Temp.Sub("leer")).Exit);
    }

    [Fact]
    public void Brief_genau_eine_Zeile_je_Anlage_die_schlechteste_zuerst()
    {
        using var rig = new Rig();
        rig.DueAtChristmas();
        const string line = "RIEGEL WARNING - Linie 7: 1 exception expired, 1 measure overdue, 2 snapshots stale" +
                            " | machines=2 expired=1 expiring=0 pending=0 overdue=1 stale=2 incomplete=0 clock=0 unknown=0";
        Assert.Equal(line, rig.Status("--brief").Out.TrimEnd());

        // Anlage mit frischem Export, Name mit Zeichen, die in der Zeile nichts zu suchen haben
        var clean = rig.NewPlant("Halle | 2\u001b[2J\nRIEGEL OK - x");
        var export = SnapshotFile.Write(RiegelJson.ReadFile<Snapshot>(Rig.Export(Office), 1 << 24) with { CollectedAtUtc = rig.Clock.Now.AddDays(-1) }, rig.Temp.Sub("frisch"));
        Assert.InRange(rig.Run("import", export, "--plant", clean).Exit, 0, 2);
        var broken = rig.NewPlant("Kaputt");
        File.WriteAllText(Path.Combine(broken, "riegel-plant.json"), "{ kein JSON");
        var missing = Path.Combine(rig.Temp.Path, "fehlt");

        // Dieselbe Anlage zweimal genannt ist eine; eine unlesbare hält die übrigen nicht auf
        var all = rig.Run("status", "--plant", clean, rig.Plant, "--plant", broken, missing, rig.Plant + Path.DirectorySeparatorChar, "--brief");
        Assert.Equal(3, all.Exit);
        var lines = Lines(all.Out);
        Assert.Equal(4, lines.Length);
        Assert.StartsWith($"RIEGEL UNKNOWN - {Path.GetFileName(broken)}: RGL-0004: ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("RIEGEL UNKNOWN - fehlt: RGL-0468: ", lines[1], StringComparison.Ordinal);
        Assert.Equal(line, lines[2]);
        Assert.Equal("RIEGEL OK - Halle / 2?[2J RIEGEL OK - x: nothing due | machines=1 expired=0 expiring=0 pending=0 overdue=0 stale=0 incomplete=0 clock=0 unknown=0", lines[3]);
        Assert.DoesNotContain(all.Out + all.Err, c => char.IsControl(c) && c is not ('\r' or '\n'));
        Assert.Equal(["RGL-0004", "RGL-0468"], Lines(all.Err).Select(l => l[..8]).Order(StringComparer.Ordinal));
        Assert.Equal(1, rig.Run("status", "--plant", clean, rig.Plant, "--brief").Exit);
    }

    [Fact]
    public void Nach_dem_Lauf_freigegebene_Ausnahme_wirkt_schon()
    {
        using var rig = new Rig();
        var finding = rig.Findings()[0];
        rig.Registers([Exception("EX-0001", finding.RuleId, All, finding.Actual)]);
        Assert.Contains("  1 approval pending" + Environment.NewLine + $"    EX-0001  {finding.RuleId}  HMI-LTSC19, W11-WG-01" + Environment.NewLine, rig.Status().Out, StringComparison.Ordinal);
        int open = rig.Json().GetProperty("machines").EnumerateArray().Sum(Open);

        Assert.Equal(0, rig.Run("exceptions", "approve", "--plant", rig.Plant, "--ids", "EX-0001", "--role", "QS", "--record", "CHG-1", "--review-by", "2027-06-01").Exit);
        Assert.Equal(ResultStatus.Fail, rig.Latest(Hmi).Results.Single(r => r.RuleId == finding.RuleId).Status); // der gespeicherte Lauf kennt sie nicht
        Assert.Equal(0, rig.Status().Exit);
        Assert.Equal(open - 2, rig.Json().GetProperty("machines").EnumerateArray().Sum(Open));

        static int Open(JsonElement machine) => new[] { "high", "medium", "low" }.Sum(t => machine.GetProperty("tokens").GetProperty(t).GetInt32());
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    public void Schreibt_nichts_auch_nicht_im_Pruefermodus(string format)
    {
        using var rig = new Rig();
        rig.DueAtChristmas();
        var before = rig.Files();
        Assert.Equal(1, rig.Status("--format", format).Exit);
        Assert.Equal(1, rig.Status("--format", format, "--read-only").Exit);
        Assert.Equal(before, rig.Files());
    }

    /// <summary>Dieselben Tokens wie <c>check --no-store</c> mit demselben Export, hier auch mit Befunden und Verschlechterungen.</summary>
    [Fact]
    public void Tokens_wie_check_fuer_jeden_Rechner()
    {
        using var rig = new Rig();
        // Voriger Export der HMI mit einer Ausnahme, die den Befund trug; heute passt sie nicht mehr zum Istwert
        var older = RiegelJson.ReadFile<Snapshot>(Rig.Export(Hmi), 1 << 24) with { CollectedAtUtc = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero) };
        var finding = rig.Findings()[0];
        rig.Registers([Exception("EX-0001", finding.RuleId, Machines(Hmi), finding.Actual).Approve(on: new(2026, 9, 1), reviewBy: new(2026, 10, 1))]);
        Assert.InRange(Cli.Run(Cli.Services(clock: new FixedClock(new(2026, 9, 2, 8, 0, 0, TimeSpan.Zero))), "import", SnapshotFile.Write(older, rig.Temp.Sub("alt")), "--plant", rig.Plant).Exit, 0, 2);
        rig.Registers([Exception("EX-0001", finding.RuleId, Machines(Hmi), "anderer Wert").Approve()]);

        foreach (var machine in rig.Json("--critical", "regression").GetProperty("machines").EnumerateArray())
        {
            var host = machine.GetProperty("host").GetString()!;
            var check = rig.Run("check", "--plant", rig.Plant, "--snapshot", Path.Combine(rig.Plant, rig.Latest(host).Snapshot.Path), "--no-store", "--format", "json").Json().GetProperty("machines")[0];
            Assert.Equal(Tokens(check), Tokens(machine));
            Assert.Equal(host == Hmi ? 1 : 0, machine.GetProperty("tokens").GetProperty("regression").GetInt32());
        }
        var status = rig.Status("--critical", "regression", "--warning", "high");
        Assert.Equal(2, status.Exit);
        Assert.Contains("  1 worse" + Environment.NewLine + $"    {finding.RuleId}  HMI-LTSC19" + Environment.NewLine, status.Out, StringComparison.Ordinal);
        int high = rig.Json().GetProperty("tokens").GetProperty("high").GetInt32();
        Assert.Contains($"  {high} open (High)" + Environment.NewLine, status.Out, StringComparison.Ordinal);
        Assert.EndsWith($" unknown=0 regression=1 high={high}", rig.Status("--critical", "regression", "--warning", "high", "--brief").Out.TrimEnd(), StringComparison.Ordinal);

        static List<(string, int)> Tokens(JsonElement machine) => [.. machine.GetProperty("tokens").EnumerateObject().Select(t => (t.Name, t.Value.GetInt32()))];
    }

    [Fact]
    public void Der_neueste_Export_zaehlt_auch_wenn_ein_aelterer_spaeter_importiert_wurde()
    {
        using var rig = new Rig();
        var older = RiegelJson.ReadFile<Snapshot>(Rig.Export(Hmi), 1 << 24) with { CollectedAtUtc = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero) };
        Assert.InRange(rig.Run("import", SnapshotFile.Write(older, rig.Temp.Sub("alt")), "--plant", rig.Plant).Exit, 0, 2);
        var status = rig.Status("--machine", "hmi-ltsc19");
        Assert.Equal(0, status.Exit);
        Assert.Contains("  1 machine, oldest snapshot of 10/16/2026 (HMI-LTSC19)", status.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Fehlender_oder_geaenderter_Export_ist_UNKNOWN_die_uebrigen_Rechner_stehen_da()
    {
        using var rig = new Rig();
        rig.DueAtChristmas();
        var export = Path.Combine(rig.Plant, rig.Latest(Office).Snapshot.Path);
        File.AppendAllText(export, " ");
        AssertUnknown("RGL-0416");
        File.Delete(export);
        AssertUnknown("RGL-0002");
        Assert.Equal(1, rig.Status("--machine", Hmi).Exit);

        void AssertUnknown(string code)
        {
            var brief = rig.Status("--brief", "--critical", "expired");
            Assert.Equal(3, brief.Exit);
            Assert.StartsWith("RIEGEL UNKNOWN - Linie 7: 1 machine not evaluated (W11-WG-01), 1 exception expired, 1 measure overdue, 1 snapshot stale | machines=2 ", brief.Out, StringComparison.Ordinal);
            Assert.EndsWith(" unknown=1", brief.Out.TrimEnd(), StringComparison.Ordinal);
            Assert.StartsWith(code + ": Linie 7, W11-WG-01: ", brief.Err, StringComparison.Ordinal);
            var text = rig.Status();
            Assert.Contains("  1 machine, oldest snapshot of 10/16/2026 (HMI-LTSC19)", text.Out, StringComparison.Ordinal);
            Assert.Contains("  Not evaluated: W11-WG-01" + Environment.NewLine + "  Result: UNKNOWN (exit code 3) – expired, overdue, stale", text.Out, StringComparison.Ordinal);
            var machine = rig.Json().GetProperty("machines")[1];
            Assert.Equal((Office, code, JsonValueKind.Null), (machine.GetProperty("host").GetString(), machine.GetProperty("error").GetProperty("code").GetString(), machine.GetProperty("tokens").ValueKind));
        }
    }

    [Fact]
    public void Rechner_ohne_Export_stehen_da_ohne_Alarm_und_eine_Anlage_ohne_Laeufe_ist_ein_Fehler()
    {
        using var rig = new Rig();
        using var plant = new TempPlant(); // HMI-TEST und W11-TEST, nur eingetragen
        var none = rig.Run("status", "--plant", plant.Folder);
        Assert.Equal(3, none.Exit);
        Assert.Equal("RGL-0472: Testanlage: Testanlage has no runs yet. Import or check a snapshot first.", none.Err.Trim());
        Assert.Equal("RIEGEL UNKNOWN - Testanlage: RGL-0472: Testanlage has no runs yet. Import or check a snapshot first.", rig.Run("status", "--plant", plant.Folder, "--brief").Out.Trim());
        var json = rig.Run("status", "--plant", plant.Folder, "--format", "json").Json().GetProperty("plants")[0];
        Assert.Equal(("RGL-0472", JsonValueKind.Null), (json.GetProperty("error").GetProperty("code").GetString(), json.GetProperty("tokens").ValueKind));

        rig.Import(plant.Folder, Office);
        var status = rig.Run("status", "--plant", plant.Folder);
        Assert.Equal(0, status.Exit);
        Assert.Contains("  No snapshot yet: HMI-TEST, W11-TEST", status.Out, StringComparison.Ordinal);
        Assert.Equal("RIEGEL OK - Testanlage: 2 machines without a snapshot | machines=1 expired=0 expiring=0 pending=0 overdue=0 stale=0 incomplete=0 clock=0 unknown=0",
            rig.Run("status", "--plant", plant.Folder, "--brief").Out.Trim());

        // Ausdrücklich genannt, ist er ein Fehler; ein unbekannter Name auch
        var named = rig.Run("status", "--plant", plant.Folder, "--machine", "HMI-TEST," + Office);
        Assert.Equal(3, named.Exit);
        Assert.StartsWith("RGL-0459: Testanlage, HMI-TEST: ", named.Err, StringComparison.Ordinal);
        var unknown = rig.Run("status", "--plant", plant.Folder, rig.Plant, "--machine", Hmi);
        Assert.Equal(3, unknown.Exit);
        Assert.StartsWith("RGL-0452: Testanlage: ", unknown.Err, StringComparison.Ordinal);
        Assert.Contains("  1 machine, oldest snapshot", unknown.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_nennt_Anlage_Rechner_und_jeden_Eintrag_einmal()
    {
        using var rig = new Rig();
        var (excepted, planned) = rig.DueAtChristmas();
        var result = rig.Status("--critical", "expired", "--format", "json").Json();
        Assert.Equal(("riegel.cli.status/1", "critical", 2, "2026-12-24"),
            (result.GetProperty("schema").GetString(), result.GetProperty("status").GetString(), result.GetProperty("exitCode").GetInt32(), result.GetProperty("today").GetString()));
        Assert.Equal(["expired"], result.GetProperty("alert").GetProperty("critical").EnumerateArray().Select(t => t.GetString()));
        var plant = Assert.Single(result.GetProperty("plants").EnumerateArray());
        Assert.Equal(("Linie 7", rig.Plant), (plant.GetProperty("name").GetString(), plant.GetProperty("folder").GetString()));
        Assert.Equal(1, plant.GetProperty("tokens").GetProperty("expired").GetInt32()); // ein Eintrag, zwei Rechner
        Assert.All(plant.GetProperty("machines").EnumerateArray(), m => Assert.Equal(1, m.GetProperty("tokens").GetProperty("expired").GetInt32()));
        Assert.Equal([(Hmi, 69, "2026-10-16T07:30:00Z"), (Office, 70, "2026-10-15T08:00:00Z")],
            plant.GetProperty("machines").EnumerateArray().Select(m => (m.GetProperty("host").GetString()!, m.GetProperty("ageDays").GetInt32(), m.GetProperty("collectedAtUtc").GetString()!)));
        Assert.Equal(rig.Latest(Hmi).Id, plant.GetProperty("machines")[0].GetProperty("runId").GetString());
        var entries = plant.GetProperty("entries").EnumerateArray().Where(e => e.GetProperty("id").ValueKind != JsonValueKind.Null).Select(e => e.GetRawText()
            .Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, entries.Count);
        Assert.StartsWith($"{{\"token\":\"expired\",\"id\":\"EX-0005\",\"ruleId\":\"{excepted}\",", entries[0], StringComparison.Ordinal);
        Assert.EndsWith("\"machines\":[\"HMI-LTSC19\",\"W11-WG-01\"],\"date\":\"2026-12-01\"}", entries[0], StringComparison.Ordinal);
        Assert.StartsWith($"{{\"token\":\"overdue\",\"id\":\"M-0001\",\"ruleId\":\"{planned}\",", entries[1], StringComparison.Ordinal);
        Assert.EndsWith("\"machines\":[\"HMI-LTSC19\"],\"date\":\"2026-11-30\"}", entries[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// Ging die Uhr des Rechners beim Import vor, holt die Zeit das ein: Ohne die Importzeit des Laufs gälte sie später als
    /// plausibel, und das Alter des Exports wäre falsch ohne Hinweis.
    /// </summary>
    [Fact]
    public void Uhr_die_beim_Import_vorging_bleibt_unplausibel_und_Erfassung_ohne_Administrator_unvollstaendig()
    {
        using var rig = new Rig();
        var plant = rig.NewPlant("Uhr");
        var ahead = RiegelJson.ReadFile<Snapshot>(Rig.Export(Hmi), 1 << 24) with { CollectedAtUtc = rig.Clock.Now.AddDays(10) };
        Assert.InRange(rig.Run("import", SnapshotFile.Write(ahead, rig.Temp.Sub("uhr")), RepoPaths.Synthetic("win11-24h2-workgroup-nonadmin"), "--plant", plant).Exit, 0, 2);
        rig.Later(new(2026, 11, 5));
        var status = rig.Run("status", "--plant", plant);
        Assert.Equal(1, status.Exit);
        Assert.Contains("  1 clock suspect" + Environment.NewLine + "    HMI-LTSC19  collected 10/28/2026", status.Out, StringComparison.Ordinal);
        Assert.Contains("  1 incomplete check" + Environment.NewLine, status.Out, StringComparison.Ordinal);
        Assert.Contains(" %, not collected as administrator" + Environment.NewLine, status.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de", "RIEGEL WARNING - Linie 7: 1 Ausnahme abgelaufen, 1 Maßnahme überfällig, 2 Erfassungen veraltet", "Prüftermin 01.12.2026", "fällig 30.11.2026", "  2 Rechner, ältester Export vom 15.10.2026 (W11-WG-01)")]
    [InlineData("es", "RIEGEL WARNING - Linie 7: 1 excepción caducada, 1 medida vencida, 2 capturas obsoletas", "revisión antes del 1/12/2026", "vence el 30/11/2026", "  2 equipos, exportación más antigua del 15/10/2026 (W11-WG-01)")]
    [InlineData("fr", "RIEGEL WARNING - Linie 7: 1 exception expirée, 1 mesure en retard, 2 collectes obsolètes", "revue avant le 01/12/2026", "échéance 30/11/2026", "  2 machines, export le plus ancien du 15/10/2026 (W11-WG-01)")]
    [InlineData("zh-Hans", "RIEGEL WARNING - Linie 7: 1 项例外已过期, 1 项措施逾期, 2 次采集已过时", "复审日期 2026/12/1", "截止 2026/11/30", "  2 台计算机，最旧的导出文件采集于 2026/10/15（W11-WG-01）")]
    public void In_jeder_Sprache_Leistungsdaten_invariant(string language, string brief, string review, string due, string machines)
    {
        using var rig = new Rig(language);
        rig.DueAtChristmas();
        Assert.Equal(brief + " | machines=2 expired=1 expiring=0 pending=0 overdue=1 stale=2 incomplete=0 clock=0 unknown=0", rig.Status("--brief").Out.TrimEnd());
        var lines = Lines(rig.Status().Out);
        Assert.Contains(machines, lines);
        Assert.Contains(lines, l => l.StartsWith("    EX-0005  ", StringComparison.Ordinal) && l.EndsWith(review, StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("    M-0001  ", StringComparison.Ordinal) && l.EndsWith(due, StringComparison.Ordinal));
    }

    [Fact]
    public void Aufruffehler()
    {
        using var rig = new Rig();
        foreach (var (args, code) in new (string[], string)[]
                 {
                     (["status"], "RGL-0453"), (["status", "--plant"], "RGL-0451"), (["status", "--plant", rig.Plant, "--warning", "alles"], "RGL-0452"),
                     (["status", "--plant", rig.Plant, "--brief", "--format", "json"], "RGL-0454"), (["status", "--plant", rig.Plant, "--alert", "state"], "RGL-0450"),
                 })
        {
            var result = rig.Run(args);
            Assert.Equal(3, result.Exit);
            Assert.StartsWith(code + ": ", result.Err, StringComparison.Ordinal);
        }
    }

    /// <summary>Strg+C beendet den Befehl, statt jede Anlage als nicht lesbar zu melden.</summary>
    [Fact]
    public void Abbruch_gilt_dem_ganzen_Befehl()
    {
        using var rig = new Rig();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(3, CommandApp.Run(Cli.Services(clock: rig.Clock), ["status", "--plant", rig.Plant], output, error, new CancellationToken(true)));
        Assert.Equal(("", "RGL-0469: Cancelled."), (output.ToString(), error.ToString().Trim()));
    }
}
