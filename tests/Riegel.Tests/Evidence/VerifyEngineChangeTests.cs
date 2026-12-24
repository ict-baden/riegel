// SPDX-License-Identifier: MIT
using Riegel.Core.About;
using Riegel.Core.Evidence;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Evidence;

/// <summary>
/// Paket einer älteren Riegel-Version, deren Auswertung sich seitdem geändert hat: „engineChanged“ mit Exitcode 1 statt
/// „mismatch“ (Exitcode 2, der Befund für Manipulation) – aber nur, wenn die Änderung wirklich jede Abweichung erklärt,
/// und nie „reproduced“. Die Änderung ist hier vorgegeben: NET-08 (RequireSecuritySignature) seit 1.1.0.
/// </summary>
public sealed class VerifyEngineChangeTests
{
    private const string Changed = "NET-08";
    private const string Untouched = "LOGON-10";

    private static readonly EngineChanges Changes = new([new EngineChange("1.1.0", c => c is RegistryCheck { Value: "RequireSecuritySignature" })]);

    /// <summary>
    /// Standardpaket, in dem jeder Lauf von <paramref name="version"/> stammt und <paramref name="change"/> die Ergebnisse
    /// ersetzt; Zählungen, Manifest und Prüfsummen passen dazu, wenn <paramref name="recount"/> gesetzt ist.
    /// </summary>
    private static string Packed(EvidenceFixture f, string version, Func<RuleResult, RuleResult> change, bool recount = true)
    {
        f.Standard();
        var zip = f.Write();
        EvidenceFixture.Rewrite(zip, e =>
        {
            foreach (var path in e.Keys.Where(k => k.EndsWith(".results.json", StringComparison.Ordinal)).ToList())
            {
                var run = RiegelJson.Deserialize<Run>(e[path]);
                List<RuleResult> results = [.. run.Results.Select(change)];
                var (summary, categories) = f.Services.Scoring.Score(results, f.Catalogue, null, false);
                run = run with { Results = results, Tool = run.Tool with { Version = version } };
                e[path] = RiegelJson.SerializeToUtf8Bytes(recount ? run with { Summary = summary, Categories = categories } : run);
            }
            var manifest = RiegelJson.Deserialize<EvidenceManifest>(e[EvidenceLayout.Manifest]);
            e[EvidenceLayout.Manifest] = RiegelJson.SerializeToUtf8Bytes(manifest with { Tool = manifest.Tool with { Version = version } });
        }, rehash: true);
        return zip;
    }

    private static RuleResult Flip(RuleResult r) =>
        r with { Status = r.Status == ResultStatus.Fail ? ResultStatus.Pass : ResultStatus.Fail, Actual = "7", Flags = r.Flags & ~ResultFlags.MeasurePlanned, Details = ["früher anders"] };

    /// <summary>Wie die ältere Version es geschrieben hätte: die Register gelten auch für das andere Ergebnis (Maßnahme M-0001).</summary>
    private static RuleResult OldResult(RuleResult r) =>
        r.RuleId != Changed ? r : Flip(r) is { Status: ResultStatus.Fail } open ? open with { Flags = open.Flags | ResultFlags.MeasurePlanned } : Flip(r);

    private static VerifyResult Verify(EvidenceFixture f, string zip) =>
        new EvidencePack(f.Services, () => f.Catalogue, changes: Changes).Verify(zip, ReadLimits.Default);

    private static string Codes(VerifyResult result) => result.Status + "\n" + string.Join("\n", result.Findings.Select(x => $"{x.Code} {x.RuleId} {x.Message}"));

    [Fact]
    public void Abweichung_nur_bei_seitdem_geaenderter_Auswertung_ist_nicht_nachgeprueft_mit_Exitcode_1()
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, "1.0.0", OldResult));
        Assert.True(result.Status == VerifyStatus.EngineChanged, Codes(result));
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("1.0.0", result.PackedEngineVersion);
        Assert.Equal(["HMI-TEST: NET-08", "W11-TEST: NET-08"], result.EngineChanged);
        Assert.Equal(2, result.Findings.Count);
        Assert.All(result.Findings, x =>
        {
            Assert.Equal(RglCodesDataOutputs.EngineChanged, x.Code);
            Assert.Equal(Changed, x.RuleId);
            Assert.Contains("1.1.0", x.Message, StringComparison.Ordinal);
            Assert.Contains("1.0.0", x.Message, StringComparison.Ordinal);
            Assert.Contains("status:", x.Message, StringComparison.Ordinal);
        });
        Assert.Equal("engineChanged", System.Text.Json.JsonDocument.Parse(RiegelJson.SerializeToUtf8Bytes(result)).RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void Dieselbe_Abweichung_ohne_Eintrag_in_der_Liste_bleibt_eine_Abweichung()
    {
        using var f = new EvidenceFixture();
        var zip = Packed(f, "1.0.0", OldResult);
        var result = new EvidencePack(f.Services, () => f.Catalogue, changes: new EngineChanges([])).Verify(zip, ReadLimits.Default);
        Assert.Equal(VerifyStatus.Mismatch, result.Status);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(result.Findings, x => x.Code == RglCodesDataOutputs.ResultMismatch && x.RuleId == Changed);
    }

    [Fact]
    public void Paket_einer_aelteren_Version_ohne_Abweichung_wird_reproduziert()
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, "1.0.0", r => r));
        Assert.True(result.Status == VerifyStatus.Reproduced, Codes(result));
        Assert.Empty(result.EngineChanged);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Weitere_geaenderte_Regel_ist_eine_Abweichung()
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, "1.0.0", r => r.RuleId == Untouched ? r with { Actual = "gefälscht" } : OldResult(r)));
        Assert.True(result.Status == VerifyStatus.Mismatch, Codes(result));
        Assert.Equal(2, result.ExitCode);
        Assert.All(result.Findings.Where(x => x.Code == RglCodesDataOutputs.ResultMismatch), x => Assert.Equal(Untouched, x.RuleId));
        Assert.Contains(result.Findings, x => x.Code == RglCodesDataOutputs.ResultMismatch);
        Assert.Contains(result.Findings, x => x.Code == RglCodesDataOutputs.EngineChanged && x.RuleId == Changed);
    }

    /// <summary>Paket der prüfenden Version selbst, einer Version nach der Änderung und mit einer Angabe, die keine Version ist.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("1.2.0")]
    [InlineData("1.1.0-ci.7", VerifyStatus.EngineChanged)]
    [InlineData("0.9")]
    [InlineData("alt")]
    public void Nur_eine_Version_vor_der_Aenderung_erklaert_die_Abweichung(string? version, VerifyStatus expected = VerifyStatus.Mismatch)
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, version ?? AppInfo.Version, OldResult));
        Assert.True(result.Status == expected, Codes(result));
    }

    [Fact]
    public void Zaehlungen_muessen_zu_den_gepackten_Ergebnissen_passen()
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, "1.0.0", OldResult, recount: false));
        Assert.True(result.Status == VerifyStatus.Mismatch, Codes(result));
        Assert.Contains(result.Findings, x => x.Code == RglCodesDataOutputs.SummaryMismatch);
    }

    /// <summary>Schweregrad, Ausnahme und Maßnahme kommen aus Katalog und Registern, nicht aus der geänderten Auswertung.</summary>
    [Theory]
    [InlineData("severity")]
    [InlineData("exceptionId")]
    [InlineData("measureId")]
    [InlineData("flags")]
    public void Schweregrad_und_Registerangaben_einer_betroffenen_Regel_bleiben_eine_Abweichung(string field)
    {
        using var f = new EvidenceFixture();
        var result = Verify(f, Packed(f, "1.0.0", r => r.RuleId != Changed ? r : field switch
        {
            "severity" => OldResult(r) with { Severity = Severity.Low },
            "exceptionId" => OldResult(r) with { Status = ResultStatus.Exception, ExceptionId = "EX-9999" },
            "measureId" => OldResult(r) with { MeasureId = null },
            _ => OldResult(r) with { Flags = r.Flags | ResultFlags.MeasureOverdue },
        }));
        Assert.True(result.Status == VerifyStatus.Mismatch, Codes(result));
        Assert.Contains(result.Findings, x => x.Code == RglCodesDataOutputs.ResultMismatch && x.RuleId == Changed);
    }

    [Fact]
    public void Aenderung_gilt_auch_fuer_verknuepfte_Pruefungen_und_nur_fuer_aeltere_Versionen()
    {
        var hit = RuleBuilder.Check("NET-08", "network").Registry(@"HKLM\X", "RequireSecuritySignature", RegValueType.Dword, CheckOperator.Eq, 1, WhenMissing.Fail).Build().Check;
        var other = RuleBuilder.Check("NET-09", "network").Registry(@"HKLM\X", "Anderer", RegValueType.Dword, CheckOperator.Eq, 1, WhenMissing.Fail).Build().Check;
        Assert.NotNull(Changes.Since("1.0.0", "1.1.0", hit));
        Assert.NotNull(Changes.Since("1.0.0", "1.1.0", new AllOfCheck([other, new NotCheck(hit)])));
        Assert.Null(Changes.Since("1.0.0", "1.1.0", other));
        Assert.Null(Changes.Since("1.1.0", "1.1.0", hit));
        Assert.Null(Changes.Since("1.1.0-ci.7", "1.1.0-ci.7", hit));
        Assert.NotNull(Changes.Since("1.1.0-ci.7", "1.1.0", hit));
        Assert.Null(Changes.Since("1.1.0", "1.2.0", hit));
        Assert.Null(Changes.Since("", "1.1.0", hit));
        Assert.Null(Changes.Since("1.0.0", "1.1.0", null));
        // Die neueste Änderung zählt: Sie nennt die Version, ab der das heutige Ergebnis gilt
        var twice = new EngineChanges([new EngineChange("1.10.0", _ => true), new EngineChange("1.9.0", _ => true)]);
        Assert.Equal("1.10.0", twice.Since("1.0.0", "2.0.0", hit)!.Version);
        Assert.Equal("1.10.0", twice.Since("1.9.0", "2.0.0", hit)!.Version);
    }

    /// <summary>Große Anlagen: mehr Hinweise als die Höchstzahl machen aus einem Paket kein abweichendes.</summary>
    [Fact]
    public void Weggelassene_Hinweise_zaehlen_nicht_als_Abweichung()
    {
        var notes = new EvidenceVerifier.Findings(max: 2);
        for (int i = 0; i < 5; i++) notes.Add(RglCodesDataOutputs.EngineChanged, null, "HMI-TEST", Changed, "Hinweis");
        notes.Close();
        Assert.False(notes.AnyMismatch);
        Assert.Equal(3, notes.List.Count);
        Assert.Contains("+3", notes.List[^1].Message, StringComparison.Ordinal);

        var mixed = new EvidenceVerifier.Findings(max: 2);
        for (int i = 0; i < 2; i++) mixed.Add(RglCodesDataOutputs.EngineChanged, null, "HMI-TEST", Changed, "Hinweis");
        mixed.Add(RglCodesDataOutputs.ResultMismatch, null, "HMI-TEST", Untouched, "abweichend");
        mixed.Close();
        Assert.True(mixed.AnyMismatch);
        Assert.Equal(RglCodesDataOutputs.ResultMismatch, mixed.List[^1].Code);
    }

    /// <summary>Keine Änderung vor der Basisversion vergessen: Eine Liste, die der Version vorauseilt, träfe eigene Pakete.</summary>
    [Fact]
    public void Ausgelieferte_Aenderungen_nennen_keine_kuenftige_Version()
    {
        var current = Version.Parse(AppInfo.Version.Split('-')[0]);
        Assert.All(EngineChanges.Released.Changes, c => Assert.True(Version.Parse(c.Version) <= current,
            $"EngineChanges nennt {c.Version}, die Basisversion ist {current} (Directory.Build.props)"));
    }
}
