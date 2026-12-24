// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Cli;

/// <summary>
/// Einen Rechner aus der Anlage nehmen: Riegel hat dafür keine Funktion, docs/data-and-privacy.md beschreibt den Weg über
/// die Dateien. Der Test geht genau die Pfade der Doku; fehlt dort einer, kommt der Rechner wieder.
/// </summary>
public sealed partial class MachineRemovalTests
{
    private const string Gone = "HMI-TEST";
    private const string Stays = "W11-TEST";

    [Fact]
    public void Nach_dem_Weg_der_Doku_kennt_die_Anlage_den_Rechner_nicht_mehr()
    {
        using var culture = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var inbox = temp.Sub("eingang");
        SnapshotBuilder.Windows10Ltsc2019(Gone).CollectedAt(new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero)).WriteTo(inbox);
        SnapshotBuilder.Windows10Ltsc2019(Stays).CollectedAt(new(2026, 10, 16, 9, 0, 0, TimeSpan.Zero)).WriteTo(inbox);
        Cli.Run("import", inbox, "--plant", plant.Folder);
        var finding = RiegelJson.ReadFile<Run>(Directory.GetFiles(plant.PathOf("runs/" + Gone)).Single(), 1 << 24).Results.First(r => r.Status == ResultStatus.Fail && r.Actual is not null);
        RiegelJson.WriteFile(plant.PathOf("exceptions.json"),
            Set([Exception("EX-0001", finding.RuleId, Machines(Gone), accepted: finding.Actual)], plantId: plant.Plant.Id).Exceptions);
        Ok("approve", "--plant", plant.Folder, "--machine", Gone, Stays, "--role", "QS", "--record", "CHG-1");
        Ok("remediate", "--plant", plant.Folder, "--machine", Gone);
        var before = Report("vorher");
        Assert.Contains(Gone, Csv(before), StringComparison.Ordinal);

        // Der Weg aus der Doku: die genannten Ordner und Dateien, dann der Eintrag in riegel-plant.json
        var paths = DocumentedPaths();
        Assert.Equal(["snapshots/<host>/", "runs/<host>/", "approved/<host>.json", "history/approved/<host>/", "remediation/<host>/"], paths);
        foreach (var path in paths.Select(p => plant.PathOf(p.Replace("<host>", Gone, StringComparison.Ordinal).TrimEnd('/'))))
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else
            {
                Assert.True(File.Exists(path), path + " fehlt");
                File.Delete(path);
            }
        }
        var file = plant.PathOf(TempPlant.PlantFile);
        var node = JsonNode.Parse(File.ReadAllText(file))!;
        var machines = node["machines"]!.AsArray();
        machines.Remove(machines.Single(m => m!["hostName"]!.GetValue<string>() == Gone));
        File.WriteAllText(file, node.ToJsonString());

        // Bericht und Paket ohne den Rechner; auch das Auswerten aller Exporte holt ihn nicht zurück
        Assert.NotEqual(3, Cli.Run("import", plant.PathOf("snapshots"), "--plant", plant.Folder, "--reevaluate").Exit);
        var after = Report("nachher");
        Assert.Contains(Stays, Csv(after), StringComparison.Ordinal);
        Assert.DoesNotContain(Gone, Csv(after), StringComparison.Ordinal);
        var unknown = Cli.Run("status", "--plant", plant.Folder, "--machine", Gone);
        Assert.Equal(3, unknown.Exit);
        Assert.Contains("RGL-0452", unknown.Err, StringComparison.Ordinal);
        Ok("verify", Pack(after));

        // Was bleibt: der Warnhinweis im Register, der Importnachweis und ältere Pakete, die weiter nachprüfbar sind
        Assert.Contains("RGL-0426", Cli.Run("exceptions", "validate", "--plant", plant.Folder).ToString(), StringComparison.Ordinal);
        Assert.Contains(Directory.GetFiles(plant.PathOf("imports")), f => File.ReadAllText(f).Contains(Gone, StringComparison.Ordinal));
        Ok("verify", Pack(before));

        string Report(string name)
        {
            var folder = Path.Combine(temp.Path, name);
            Ok("report", "--plant", plant.Folder, "--format", "csv", "--evidence", "--out", folder);
            return folder;
        }
    }

    private static void Ok(params string[] args)
    {
        var result = Cli.Run(args);
        Assert.True(result.Exit == 0, result.ToString());
    }

    private static string Csv(string folder) => File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "results.csv", SearchOption.AllDirectories)));

    private static string Pack(string folder) => Assert.Single(Directory.GetFiles(folder, "*.zip"));

    /// <summary>Die Pfade mit „&lt;host&gt;“ aus Schritt 1 im Abschnitt „Deleting data“.</summary>
    private static List<string> DocumentedPaths()
    {
        var doc = File.ReadAllText(Path.Combine(RepoPaths.Root, "docs", "data-and-privacy.md"));
        var start = doc.IndexOf("- **One machine:**", StringComparison.Ordinal);
        var step = doc[doc.IndexOf("  1. ", start, StringComparison.Ordinal)..doc.IndexOf("  2. ", start, StringComparison.Ordinal)];
        return [.. HostPath().Matches(step).Select(m => m.Groups[1].Value.Replace('\\', '/'))];
    }

    [GeneratedRegex(@"`([^`]*<host>[^`]*)`")]
    private static partial Regex HostPath();
}
