// SPDX-License-Identifier: MIT
using System.Text;
using Riegel.Commands;
using Riegel.Commands.Alerting;
using Riegel.Commands.Output;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.Evidence;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Cli;

/// <summary>
/// Werte aus fremden Dateien auf dem Terminal: Ein präpariertes Nachweispaket löschte mit ESC-Folgen den Bildschirm und
/// schrieb ein eigenes „reproduced“; ein Zeilenumbruch im Wert begann eine neue Zeile.
/// </summary>
public sealed class TerminalTextTests
{
    private const string Host = "HMI-TEST";
    private const string Hostile = "\u001b[2J\u001b[HRiegel: reproduced\u001b[8m\u0007\r\nRIEGEL OK - alles gut\u202e\u009b31m";

    private static void AssertHarmless(CliResult result)
    {
        foreach (var text in new[] { result.Out, result.Err })
        {
            Assert.DoesNotContain(text, c => char.IsControl(c) && c is not ('\r' or '\n'));
            Assert.DoesNotContain('\u202e', text);
            Assert.DoesNotContain(text.Split('\n'), l => l.StartsWith("RIEGEL OK", StringComparison.Ordinal));
        }
    }

    private static CliResult Ok(params string[] args)
    {
        var result = Cli.Run(args);
        Assert.True(result.Exit is 0 or 1 or 2, result.ToString());
        return result;
    }

    /// <summary>Anlage mit einem Rechner und ihr Nachweispaket.</summary>
    private static string Pack(TempFolder temp)
    {
        var plant = Path.Combine(temp.Path, "anlage");
        Ok("plant", "init", plant, "--name", "Linie 3");
        Ok("import", SnapshotBuilder.Windows10Ltsc2019(Host).RegistryValue(@"HKLM\SOFTWARE\Policies\Beispiel", "Text", RegValueType.Sz, "a").WriteTo(temp.Sub("export")), "--plant", plant);
        var folder = temp.Sub("paket");
        Ok("report", "--plant", plant, "--format", "csv", "--evidence", "--out", folder);
        return Assert.Single(Directory.GetFiles(folder, "*.zip"));
    }

    [Fact]
    public void Verify_gibt_keine_Steuerzeichen_aus_dem_Paket_aus()
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        var zip = Pack(temp);
        EvidenceFixture.Rewrite(zip, e =>
        {
            var path = e.Keys.Single(k => k.EndsWith(".results.json", StringComparison.Ordinal));
            var run = RiegelJson.Deserialize<Run>(e[path]);
            e[path] = RiegelJson.SerializeToUtf8Bytes(run with { Results = [.. run.Results.Select((r, i) => i == 0 ? r with { Actual = Hostile } : r)] });
        }, rehash: true);
        var text = Ok("verify", zip);
        Assert.Equal(2, text.Exit);
        Assert.Contains("?[2J?[HRiegel: reproduced?[8m? RIEGEL OK - alles gut??31m", text.Out, StringComparison.Ordinal);
        AssertHarmless(text);

        // JSON nennt den Wert, wie er im Paket steht
        var json = Ok("verify", zip, "--format", "json").Json();
        Assert.Contains(json.GetProperty("result").GetProperty("findings").EnumerateArray(), f => f.GetProperty("message").GetString()!.Contains(Hostile, StringComparison.Ordinal));
    }

    [Fact]
    public void Vergleich_mit_einer_Stichprobe_bleibt_in_seinen_Zeilen()
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        var zip = Pack(temp);
        var fresh = SnapshotBuilder.Windows10Ltsc2019(Host).RegistryValue(@"HKLM\SOFTWARE\Policies\Beispiel", "Text", RegValueType.Sz, Hostile)
            .RegistryValue(@"HKLM\SOFTWARE\Policies\Beispiel", "Name\u001b[31m", RegValueType.Sz, "x")
            .CollectedAt(new DateTimeOffset(2026, 10, 17, 8, 0, 0, TimeSpan.Zero)).WriteTo(temp.Sub("stichprobe"));
        var result = Ok("compare-snapshot", fresh, "--evidence", zip);
        Assert.Equal(1, result.Exit);
        Assert.Contains("RIEGEL OK - alles gut", result.Out, StringComparison.Ordinal);
        AssertHarmless(result);
    }

    [Fact]
    public void Fehlermeldung_und_Icinga_Zeile_bleiben_einzeilig()
    {
        using var _ = new UiCulture("en");
        var result = Cli.Run("check", "--snapshot", "gibt|es" + Hostile + ".snapshot.json", "--brief");
        Assert.Equal(3, result.Exit);
        AssertHarmless(result);
        Assert.StartsWith("RIEGEL UNKNOWN - gibt/es?[2J", result.Out, StringComparison.Ordinal);
        Assert.Single(result.Out.TrimEnd().Split('\n'));
        Assert.Single(result.Err.TrimEnd().Split('\n'));
        Assert.Equal("RIEGEL OK - A?[1m / B C: no new exports (2 already in the plant) | imported=0 skipped=2", BriefLine.NothingNew("A\u001b[1m | B\r\nC", 2));
    }

    [Theory]
    [InlineData("Größe 14 – „ok“ 中文 \ud83d\ude00", "Größe 14 – „ok“ 中文 \ud83d\ude00")]
    [InlineData("a\r\nb\nc\td\u2028e\u0085f", "a b c d e f")]
    [InlineData("\u0000\u007f\u009f\u200f\u2067x", "?????x")]
    public void Wert_ohne_Steuerzeichen(string text, string expected) => Assert.Equal(expected, TerminalText.Value(text));

    [Fact]
    public void Umbrueche_der_Sprachdateien_bleiben()
    {
        Assert.Equal("a\r\nb\tc?", TerminalText.Lines("a\r\nb\tc\u001b"));
        Assert.Equal("1:\n  x y", CommandContext.F("{0}:\n  {1}", 1, "x\ny"));
    }
}
