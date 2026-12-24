// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Riegel.Core.Evidence;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Cli;

/// <summary>
/// Bericht und Nachweispaket nach Änderungen an der Anlage: Eine freigegebene Ausnahme stand im Bericht weiter als „nicht
/// erfüllt“, ohne ein Wort dazu, und ein Paket nach geänderter Einstellung nannte <c>verify</c> abweichend.
/// </summary>
public sealed class ReportFreshnessTests
{
    private const string Host = "HMI-TEST";

    private sealed class Rig : IDisposable
    {
        private readonly UiCulture _culture = new("en");
        private readonly TempFolder _temp = new();
        private int _reports;

        public Rig(string name = "Linie 3")
        {
            Plant = Path.Combine(_temp.Path, "anlage");
            Ok("plant", "init", Plant, "--name", name);
            Import(Host, new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero));
        }

        public string Plant { get; }

        public void Import(string host, DateTimeOffset collected) =>
            Run("import", SnapshotBuilder.Windows10Ltsc2019(host).CollectedAt(collected).WriteTo(_temp.Sub("eingang")), "--plant", Plant);

        public CliResult Run(params string[] args) => Cli.Run(args);

        public CliResult Ok(params string[] args)
        {
            var result = Run(args);
            Assert.True(result.Exit == 0, result.ToString());
            return result;
        }

        public (CliResult Result, string Folder) Report(params string[] options)
        {
            var folder = Path.Combine(_temp.Path, "bericht" + _reports++);
            return (Run(["report", "--plant", Plant, "--format", "csv", "--out", folder, .. options]), folder);
        }

        /// <summary>Status und Ausnahme einer Regel in results.csv.</summary>
        public static string Line(string folder, string ruleId) =>
            File.ReadAllLines(Assert.Single(Directory.GetFiles(folder, "results.csv", SearchOption.AllDirectories))).Single(l => l.Contains(ruleId, StringComparison.Ordinal));

        public Run Latest(string host = Host) => RiegelJson.ReadFile<Run>(Directory.GetFiles(Path.Combine(Plant, "runs", host)).Order(StringComparer.Ordinal).Last(), 1 << 24);

        /// <summary>Ausnahme zum ersten offenen Befund beantragen und freigeben; gibt die Regel zurück.</summary>
        public string ApproveException()
        {
            var finding = Latest().Results.First(r => r.Status == ResultStatus.Fail && r.Actual is not null);
            var plantId = JsonNode.Parse(File.ReadAllText(Path.Combine(Plant, "riegel-plant.json")))!["id"]!.GetValue<string>();
            RiegelJson.WriteFile(Path.Combine(Plant, "exceptions.json"), Set([Exception("EX-0001", finding.RuleId, Machines(Host), accepted: finding.Actual)], plantId: plantId).Exceptions);
            Ok("exceptions", "approve", "--plant", Plant, "--ids", "EX-0001", "--role", "QS", "--record", "CHG-1", "--review-by", "2027-06-01");
            return finding.RuleId;
        }

        public void Setting(string name, int value)
        {
            var file = Path.Combine(Plant, "riegel-plant.json");
            var node = JsonNode.Parse(File.ReadAllText(file))!;
            node["settings"]![name] = value;
            File.WriteAllText(file, node.ToJsonString());
        }

        public void Dispose()
        {
            _temp.Dispose();
            _culture.Dispose();
        }
    }

    [Fact]
    public void Freigegebene_Ausnahme_steht_mit_reevaluate_im_Bericht_sonst_warnt_er()
    {
        using var rig = new Rig();
        var before = rig.Report();
        Assert.True(before.Result.Exit == 0, before.Result.ToString());
        Assert.Equal("", before.Result.Err);

        var rule = rig.ApproveException();
        var stale = rig.Report();
        Assert.Equal(0, stale.Result.Exit);
        Assert.Contains("the results of 1 machine are from before: HMI-TEST. Evaluate it again with report --reevaluate", stale.Result.Err, StringComparison.Ordinal);
        Assert.Contains("fail", Rig.Line(stale.Folder, rule), StringComparison.Ordinal);
        Assert.DoesNotContain("EX-0001", Rig.Line(stale.Folder, rule), StringComparison.Ordinal);

        var fresh = rig.Report("--reevaluate");
        Assert.Equal(0, fresh.Result.Exit);
        Assert.Equal("1 machine evaluated again: HMI-TEST", fresh.Result.Err.Trim());
        Assert.Contains("exception", Rig.Line(fresh.Folder, rule), StringComparison.Ordinal);
        Assert.Contains("EX-0001", Rig.Line(fresh.Folder, rule), StringComparison.Ordinal);

        // Nichts mehr zu tun: keine Warnung, kein weiterer Lauf
        int runs = Directory.GetFiles(Path.Combine(rig.Plant, "runs", Host)).Length;
        Assert.Equal("", rig.Report("--reevaluate").Result.Err);
        Assert.Equal(runs, Directory.GetFiles(Path.Combine(rig.Plant, "runs", Host)).Length);
    }

    /// <summary>Nur Register geändert: Das Paket enthält die Fassung des Laufs und bleibt nachprüfbar; es gibt die Warnung.</summary>
    [Fact]
    public void Nachweispaket_nach_geaendertem_Register_ist_nachpruefbar()
    {
        using var rig = new Rig();
        // Erst eine Fassung in history/, mit der ausgewertet wird, dann die Freigabe
        rig.ApproveException();
        rig.Report("--reevaluate");
        rig.Ok("exceptions", "approve", "--plant", rig.Plant, "--ids", "EX-0001", "--role", "QS", "--record", "CHG-2", "--review-by", "2026-11-01");
        var (result, folder) = rig.Report("--evidence");
        Assert.True(result.Exit == 0, result.ToString());
        Assert.Contains("--reevaluate", result.Err, StringComparison.Ordinal);
        rig.Ok("verify", Assert.Single(Directory.GetFiles(folder, "*.zip")));
    }

    [Fact]
    public void Nachweispaket_nach_geaenderter_Einstellung_erst_nach_neuer_Auswertung()
    {
        using var rig = new Rig();
        // Ohne Wirkung auf die Ergebnisse bleibt alles, wie es war
        rig.Setting("staleDays", 3650);
        Assert.Equal((0, ""), (rig.Report("--evidence").Result.Exit, rig.Report("--evidence").Result.Err));

        rig.Setting("updateMaxDays", 3650);
        var (refused, folder) = rig.Report("--evidence");
        Assert.Equal(3, refused.Exit);
        Assert.StartsWith(RglCodesDataOutputs.RunOutdated + ": ", refused.Err, StringComparison.Ordinal);
        Assert.Contains(Host, refused.Err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(folder)); // auch kein halber Bericht
        // Ein Bericht ohne Paket geht, mit Warnung
        Assert.Contains("--reevaluate", rig.Report().Result.Err, StringComparison.Ordinal);

        var (done, packed) = rig.Report("--evidence", "--reevaluate");
        Assert.True(done.Exit == 0, done.ToString());
        rig.Ok("verify", Assert.Single(Directory.GetFiles(packed, "*.zip")));
    }

    [Fact]
    public void Nur_die_gewaehlten_Rechner()
    {
        using var rig = new Rig();
        rig.Import("W11-TEST", new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero));
        rig.ApproveException();
        Assert.Equal("", rig.Report("--machine", "W11-TEST").Result.Err);
        Assert.Contains(Host, rig.Report("--machine", Host).Result.Err, StringComparison.Ordinal);
    }

    /// <summary>Die Übersicht zeigt dieselben gespeicherten Läufe wie der Bericht, schwieg aber zu veralteten; jetzt nennt sie Anlage und Rechner.</summary>
    [Fact]
    public void Uebersicht_warnt_vor_veralteten_Laeufen_je_Anlage()
    {
        using var rig = new Rig();
        using var other = new Rig("Linie 4");
        using var temp = new TempFolder();
        CliResult Summary() => rig.Ok("summary", "--plant", rig.Plant, other.Plant, "--out", temp.Path, "--language", "en");
        Assert.Equal("", Summary().Err);

        rig.ApproveException();
        Assert.Equal("Warning: registers, settings, baselines or rule catalogue changed after the evaluation; the results of 1 machine are from before: "
            + "Linie 3 (HMI-TEST). Evaluate it again with report --reevaluate.", Summary().Err.Trim());
        other.Setting("updateMaxDays", 3650);
        Assert.Contains("the results of 2 machines are from before: Linie 3 (HMI-TEST), Linie 4 (HMI-TEST).", Summary().Err, StringComparison.Ordinal);

        Assert.Equal(0, rig.Report("--reevaluate").Result.Exit);
        Assert.Equal(0, other.Report("--reevaluate").Result.Exit);
        Assert.Equal("", Summary().Err);
    }

    [Fact]
    public void Im_Pruefermodus_wird_nichts_neu_ausgewertet()
    {
        using var rig = new Rig();
        rig.ApproveException();
        var refused = rig.Report("--reevaluate", "--read-only").Result;
        Assert.Equal(3, refused.Exit);
        Assert.Contains("RGL-0457", refused.Err, StringComparison.Ordinal);
        var warned = rig.Report("--read-only").Result;
        Assert.Equal(0, warned.Exit);
        Assert.Contains("--reevaluate", warned.Err, StringComparison.Ordinal);
    }

    /// <summary><c>import &lt;Anlage&gt;/snapshots --reevaluate</c> endete mit RGL-0470, weil die Exporte je Rechner in einem Unterordner liegen.</summary>
    [Fact]
    public void Ordner_snapshots_steht_fuer_den_neuesten_Export_jedes_Rechners()
    {
        using var rig = new Rig();
        rig.Import(Host, new(2026, 10, 17, 8, 0, 0, TimeSpan.Zero));
        rig.Import("W11-TEST", new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero));
        var rule = rig.ApproveException();
        var snapshots = Path.Combine(rig.Plant, "snapshots") + Path.DirectorySeparatorChar;
        Assert.Contains("RGL-0470", rig.Run("import", snapshots, "--plant", rig.Plant).Err, StringComparison.Ordinal);

        var json = rig.Run("import", snapshots, "--plant", rig.Plant, "--reevaluate", "--format", "json").Json();
        Assert.Equal(["HMI-TEST_20261017T080000Z.snapshot.json", "W11-TEST_20261015T080000Z.snapshot.json"],
            json.GetProperty("machines").EnumerateArray().Select(m => m.GetProperty("source").GetString()));
        Assert.Equal(ResultStatus.Exception, rig.Latest().Results.Single(r => r.RuleId == rule).Status);
        // Der Ordner eines Rechners steht weiter für alle seine Exporte
        json = rig.Run("import", Path.Combine(snapshots, Host), "--plant", rig.Plant, "--reevaluate", "--format", "json").Json();
        Assert.Equal(2, json.GetProperty("machines").GetArrayLength());
    }
}
