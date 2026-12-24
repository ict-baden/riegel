// SPDX-License-Identifier: MIT
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Parsing.ParsingSamples;

namespace Riegel.Tests.Cli;

/// <summary>
/// Eine Baseline, die Riegel nicht auswerten kann, kommt nicht in die Anlage; liegt sie dort schon (Import mit Riegel 1.0.0),
/// nennt jeder Befehl sie beim Namen, und <c>baseline remove</c> geht trotzdem.
/// </summary>
public sealed class BaselineCommandTests
{
    private const string Header = "id,title,severity,type,key,value,op,expected,valueType\n";

    private static string Snapshot(TempFolder temp) =>
        SnapshotBuilder.Windows10Ltsc2019("HMI-TEST").CollectedAt(TestRuns.Collected).WriteTo(temp.Sub("export"));

    /// <summary>Der Rechner lässt sich weiter prüfen; die Baseline ist im Lauf, wenn <paramref name="ruleId"/> genannt ist.</summary>
    private static void AssertUsable(TempPlant plant, string snapshot, string? ruleId = null)
    {
        var check = Cli.Run("check", "--plant", plant.Folder, "--snapshot", snapshot, "--no-store", "--format", "json");
        Assert.True(check.Exit is 0 or 1 or 2, check.ToString());
        if (ruleId is not null) Assert.Contains("\"" + ruleId + "\"", check.Out, StringComparison.Ordinal);
        Assert.Equal(0, Cli.Run("exceptions", "list", "--plant", plant.Folder).Exit);
    }

    [Fact]
    public void Nicht_auswertbare_Baseline_wird_abgelehnt_und_die_Anlage_bleibt_benutzbar()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var snapshot = Snapshot(temp);
        var csv = Path.Combine(temp.Path, "k.csv");
        File.WriteAllText(csv, Header + "K1,V,high,registry,HKLM\\SOFTWARE\\Policies\\K,W,in,a;b,multi_sz\n");
        var json = Path.Combine(temp.Path, "k.json");
        RiegelJson.WriteFile(json, new BaselineFile(SchemaIds.Baseline, "kunde", "Kunde", null, null, null, null, [Bad]));
        foreach (var (source, code) in new[] { (csv, "RGL-0284"), (json, RglCodesEngine.OperatorMismatch) })
        {
            var import = Cli.Run("baseline", "import", source, "--plant", plant.Folder, "--name", "kunde");
            Assert.Equal(3, import.Exit);
            Assert.Contains(code, import.Err, StringComparison.Ordinal);
            Assert.False(Directory.Exists(plant.PathOf("baselines")));
            AssertUsable(plant, snapshot);
        }
    }

    [Fact]
    public void GPO_mit_Binaerwert_laesst_sich_importieren_und_auswerten()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var gpo = temp.Sub("gpo");
        File.WriteAllBytes(Path.Combine(gpo, "registry.pol"), Pol((@"Software\Policies\Microsoft\SystemCertificates\Root\Certificates\AB", "Blob", 3, [1, 2, 3, 4, 5, 6])));
        var import = Cli.Run("baseline", "import", gpo, "--plant", plant.Folder, "--name", "kunde");
        Assert.True(import.Exit == 0, import.ToString());
        AssertUsable(plant, Snapshot(temp));
    }

    /// <summary>So legte Riegel 1.0.0 einen REG_BINARY-Wert aus einer GPO ab.</summary>
    private static BaselineRule Bad => new("K1", "Vorgabe", null, null, new RegistryCheck(@"HKLM\SOFTWARE\Policies\Kunde", "W", RegValueType.Binary, null,
        CheckOperator.Eq, JsonValues.Text("AQIDBAUG"), WhenMissing.Fail, null, null, null), null, null);

    [Fact]
    public void Schon_beschaedigte_Anlage_nennt_die_Baseline_und_entfernen_geht()
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var snapshot = Snapshot(temp);
        Directory.CreateDirectory(plant.PathOf("baselines"));
        RiegelJson.WriteFile(plant.PathOf("baselines/alt.json"), new BaselineFile(SchemaIds.Baseline, "alt", "Alt", null, null, null, null, [Bad]));
        var good = Path.Combine(temp.Path, "gut.csv");
        File.WriteAllText(good, Header + "K1,V,high,registry,HKLM\\SOFTWARE\\Policies\\K,W,eq,1,dword\n");
        foreach (var result in new[]
                 {
                     Cli.Run("check", "--plant", plant.Folder, "--snapshot", snapshot),
                     Cli.Run("exceptions", "list", "--plant", plant.Folder),
                     Cli.Run("baseline", "import", good, "--plant", plant.Folder, "--name", "gut"),
                 })
        {
            Assert.Equal(3, result.Exit);
            Assert.Contains(RglCodesEngine.OperatorMismatch, result.Err, StringComparison.Ordinal);
            Assert.Contains("IMP-alt-K1", result.Err, StringComparison.Ordinal);
            Assert.Contains("baseline remove alt", result.Err, StringComparison.Ordinal);
        }
        // Ebenso, wenn schon das Lesen der abgelegten Datei scheitert (Regel ohne Schlüssel unter HKLM)
        RiegelJson.WriteFile(plant.PathOf("baselines/alt.json"), new BaselineFile(SchemaIds.Baseline, "alt", "Alt", null, null, null, null,
            [Bad with { Check = new RegistryCheck(@"HKCU\Software\X", "W", RegValueType.Dword, null, CheckOperator.Eq, JsonValues.Number(1), WhenMissing.Fail, null, null, null) }]));
        Assert.Contains("baseline remove alt", Cli.Run("exceptions", "list", "--plant", plant.Folder).Err, StringComparison.Ordinal);
        Assert.Equal(0, Cli.Run("baseline", "list", "--plant", plant.Folder).Exit);
        Assert.Equal(0, Cli.Run("baseline", "remove", "alt", "--plant", plant.Folder).Exit);
        Assert.Equal(0, Cli.Run("baseline", "import", good, "--plant", plant.Folder, "--name", "gut").Exit);
        AssertUsable(plant, snapshot, "IMP-gut-K1");
    }
}
