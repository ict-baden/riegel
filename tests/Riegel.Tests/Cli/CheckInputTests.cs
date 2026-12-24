// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Cli;

/// <summary>Eingaben von check und import: Schlusszeile bei mehreren Exporten, neue Anlage erst nach lesbaren Exporten.</summary>
public sealed class CheckInputTests
{
    private static string Export(TempFolder temp, string host, int day) =>
        SnapshotBuilder.Windows10Ltsc2019(host).CollectedAt(new(2026, 10, day, 8, 0, 0, TimeSpan.Zero)).WriteTo(temp.Sub("eingang"));

    private static string Last(CliResult r) => r.Out.TrimEnd().Split('\n')[^1].Trim();

    /// <summary>Zwei Exporte eines Rechners hießen „for 2 machines“.</summary>
    [Theory]
    [InlineData("en", "2 machines", "for 2 exports, 1 machine")]
    [InlineData("de", "für 2 Rechner", "für 2 Exporte, 1 Rechner")]
    [InlineData("fr", "pour 2 machines", "pour 2 exports, 1 machine")]
    public void Schlusszeile_zaehlt_Rechner_und_Exporte(string language, string two, string one)
    {
        using var culture = new UiCulture(language);
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        string a = Export(temp, "HMI-TEST", 14), b = Export(temp, "HMI-TEST", 15), c = Export(temp, "W11-TEST", 15);
        Assert.EndsWith(two, Last(Cli.Run("check", "--snapshot", a, c)), StringComparison.Ordinal);
        Assert.EndsWith(one, Last(Cli.Run("check", "--snapshot", a, b)), StringComparison.Ordinal);
        Assert.EndsWith(one, Last(Cli.Run("import", a, b, "--plant", plant.Folder)), StringComparison.Ordinal);
    }

    [Fact]
    public void Falscher_Pfad_oder_verfaelschter_Export_legt_keine_Anlage_an()
    {
        using var temp = new TempFolder();
        var good = Export(temp, "HMI-TEST", 14);
        var changed = Export(temp, "W11-TEST", 15);
        File.WriteAllText(SnapshotFile.SidecarPath(changed), SnapshotFile.SidecarLine(new string('0', 64), Path.GetFileName(changed)));
        var broken = Path.Combine(temp.Sub("kaputt"), "x.snapshot.json");
        File.WriteAllText(broken, "{ kein JSON");
        var plant = Path.Combine(temp.Path, "neu");
        foreach (var (path, code) in new[] { (Path.Combine(temp.Path, "fehlt.snapshot.json"), RglCodesCommon.NotFound), (changed, "RGL-0465"), (broken, "RGL-") })
        {
            // auch wenn ein lesbarer Export davor steht
            var result = Cli.Run("check", "--plant", plant, "--snapshot", good, path);
            Assert.Equal(3, result.Exit);
            Assert.Contains(code, result.Err, StringComparison.Ordinal);
            Assert.False(Directory.Exists(plant), path);
        }
        var ok = Cli.Run("check", "--plant", plant, "--snapshot", good, "--brief");
        Assert.True(File.Exists(Path.Combine(plant, "riegel-plant.json")), ok.ToString());
        Assert.StartsWith("RIEGEL ", ok.Out, StringComparison.Ordinal);

        // Vorhandene Anlage: was vor dem Fehler lag, ist wie bisher aufgenommen
        var second = Export(temp, "HMI-B", 15);
        Assert.Equal(3, Cli.Run("check", "--plant", plant, "--snapshot", second, changed).Exit);
        Assert.True(Directory.Exists(Path.Combine(plant, "runs", "HMI-B")));
    }

    /// <summary>Der Hinweis auf eine fehlende Begleitdatei kommt auch bei einer neuen Anlage einmal je Export.</summary>
    [Fact]
    public void Hinweis_auf_fehlende_Pruefsumme_nur_einmal()
    {
        using var culture = new UiCulture("en");
        using var temp = new TempFolder();
        var export = Export(temp, "HMI-TEST", 14);
        File.Delete(SnapshotFile.SidecarPath(export));
        var result = Cli.Run("check", "--plant", Path.Combine(temp.Path, "neu"), "--snapshot", export);
        Assert.Single(result.Err.Split('\n'), l => l.Contains(".sha256", StringComparison.Ordinal));
    }
}
