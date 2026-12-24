// SPDX-License-Identifier: MIT
using Riegel.Core.About;
using Riegel.Core.Evidence;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Services;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Evidence;

/// <summary>
/// Nachweispakete, die veröffentlichte Riegel-Versionen geschrieben haben (Fixtures/evidence, unverändert): Ohne Eintrag in
/// <see cref="EngineChanges"/> darf sich kein einziges Ergebnis ändern – weder Status noch Detailtexte. Schlägt ein Test
/// hier fehl, hat jemand die Auswertung geändert: Eintrag ergänzen und die Liste unten, mit Begründung im CHANGELOG.
/// </summary>
public sealed class ReleasedPackTests
{
    private const string Pack100 = "riegel-1.0.0.evidence.zip";

    /// <summary>Ergebnisse je Paket, die diese Version anders auswertet („Rechner: Regel“).</summary>
    private static readonly Dictionary<string, string[]> Expected = new(StringComparer.Ordinal)
    {
        // 1.1.0: FW-11 zählt „alle Ports“ für fremde Programme, Dienste und Store-Apps nicht mehr; LIFE-02 wertet ein Update
        // nach dem letzten Eintrag der Build-Tabelle als höchstens so alt wie dieser; die Namen des Gast- und des
        // Administratorkontos (00e1e391, d91a2ae7) aus der GPO-Baseline vergleichen ohne Anführungszeichen
        [Pack100] =
        [
            "DC-SRV22: IMP-beispiel-gpo-00e1e391",
            "HMI-NEU-01: FW-11", "HMI-NEU-01: IMP-beispiel-gpo-00e1e391", "HMI-NEU-01: LIFE-02",
            "RUNNER-11-ARM: FW-11", "RUNNER-11-ARM: IMP-beispiel-gpo-00e1e391", "RUNNER-11-ARM: IMP-beispiel-gpo-d91a2ae7",
            "RUNNER-2022: FW-11", "RUNNER-2022: IMP-beispiel-gpo-00e1e391", "RUNNER-2022: IMP-beispiel-gpo-d91a2ae7",
            "RUNNER-2025: FW-11", "RUNNER-2025: IMP-beispiel-gpo-00e1e391",
        ],
    };

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Fixtures", "evidence");

    private static VerifyResult Verify(string zip) =>
        EvidenceFactory.Create(RiegelServices.Create(new NullPlatform(), new FixedClock())).Verify(zip, ReadLimits.Default);

    private static string Text(VerifyResult result) => result.Status + "\n" + string.Join("\n", result.Findings.Take(40).Select(x => $"{x.Code} {x.HostName} {x.RuleId} {x.Message}"));

    [Fact]
    public void Jedes_Paket_im_Ordner_wird_geprueft() =>
        Assert.Equal(Expected.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(Folder, "*.zip").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData(Pack100, "1.0.0")]
    public void Paket_weicht_nur_bei_den_Regeln_mit_geaenderter_Auswertung_ab(string file, string version)
    {
        var result = Verify(Path.Combine(Folder, file));
        var expected = Expected[file];
        Assert.True(result.Status == (expected.Length > 0 ? VerifyStatus.EngineChanged : VerifyStatus.Reproduced), Text(result));
        Assert.Equal(expected.Length > 0 ? 1 : 0, result.ExitCode);
        Assert.Equal(expected, result.EngineChanged.Order(StringComparer.Ordinal));
        Assert.Equal(version, result.PackedEngineVersion);
        Assert.Equal(5, result.SnapshotsChecked);
        Assert.Equal(1640, result.ResultsCompared);
        Assert.Empty(result.NotVerifiable);
        // Die Meldung bleibt lesbar, auch wenn eine Regel Hunderte Detailzeilen hatte
        Assert.All(result.Findings, f => Assert.InRange(f.Message.Length, 1, 1200));
    }

    /// <summary>
    /// Die geänderten Prüfungen der GPO-Baselines so eng wie möglich: Alles andere derselben Prüfart bleibt nachprüfbar.
    /// Unbegrenztes Kennwortalter kommt auf keinem Rechner des Pakets vor, deshalb hier.
    /// </summary>
    [Theory]
    [InlineData(CheckOperator.Eq, "-1", true)]
    [InlineData(CheckOperator.NotIn, "[30,0]", true)]
    [InlineData(CheckOperator.Eq, "42", false)]
    [InlineData(CheckOperator.Le, "365", false)]
    public void Nur_unbegrenzte_Sollwerte_gelten_als_geaendert(CheckOperator op, string expected, bool changed)
    {
        var value = System.Text.Json.JsonDocument.Parse(expected).RootElement;
        Assert.Equal(changed, EngineChanges.Released.Since("1.0.0", "1.1.0", new AccountPolicyCheck(AccountPolicyField.MaxPwAgeDays, op, value)) is not null);
        Assert.Equal(changed, EngineChanges.Released.Since("1.0.0", "1.1.0", new NotCheck(new AccountPolicyCheck(AccountPolicyField.LockoutDurationMin, op, value))) is not null);
        Assert.Null(EngineChanges.Released.Since("1.0.0", "1.1.0", new AccountPolicyCheck(AccountPolicyField.MinPwAgeDays, op, value)));
    }

    /// <summary>Kopie des Pakets mit geänderten Läufen, Prüfsummen und Zählungen passend dazu.</summary>
    private static string Forge(TempFolder temp, Func<Run, Run> change)
    {
        var zip = Path.Combine(temp.Path, "gefaelscht.zip");
        File.Copy(Path.Combine(Folder, Pack100), zip);
        var services = RiegelServices.Create(new NullPlatform(), new FixedClock());
        EvidenceFixture.Rewrite(zip, e =>
        {
            using var stream = new MemoryStream(e.Single(x => x.Key.StartsWith("catalogue/", StringComparison.Ordinal)).Value);
            var catalogue = services.Catalogue.Load(stream, ReadLimits.Default);
            foreach (var path in e.Keys.Where(k => k.EndsWith(".results.json", StringComparison.Ordinal)).ToList())
            {
                var run = change(RiegelJson.Deserialize<Run>(e[path]));
                var (summary, categories) = services.Scoring.Score(run.Results, catalogue, null, false);
                e[path] = RiegelJson.SerializeToUtf8Bytes(run with { Summary = summary, Categories = categories });
            }
        }, rehash: true);
        return zip;
    }

    [Fact]
    public void Faelschung_einer_unbeteiligten_Regel_im_alten_Paket_bleibt_abweichend()
    {
        using var temp = new TempFolder();
        var zip = Forge(temp, run => run.HostName != "RUNNER-2022" ? run : run with
        {
            Results = [.. run.Results.Select(r => r.RuleId == "CRED-13" ? r with { Status = r.Status == ResultStatus.Pass ? ResultStatus.Fail : ResultStatus.Pass } : r)],
        });
        var result = Verify(zip);
        Assert.True(result.Status == VerifyStatus.Mismatch, Text(result));
        Assert.Equal(2, result.ExitCode);
        // Nur die gefälschte Regel, nicht die Detailtexte aller anderen in einer fremden Sprache
        var finding = Assert.Single(result.Findings, x => x.Code == RglCodesDataOutputs.ResultMismatch);
        Assert.Equal("CRED-13", finding.RuleId);
    }
}
