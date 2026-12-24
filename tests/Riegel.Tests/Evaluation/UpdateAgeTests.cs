// SPDX-License-Identifier: MIT
using System.Globalization;
using Riegel.Core.Catalogue;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Evaluation;

/// <summary>
/// LIFE-02 mit einem Update, das neuer ist als der letzte Eintrag der Build-Tabelle: Bis 1.0.0 war jeder nach dem letzten
/// Eintrag aktualisierte Rechner „nicht prüfbar“, auch 15 Tage danach. Alles relativ zum letzten Eintrag, damit die
/// monatliche Ergänzung der Tabelle nichts an diesem Test ändert.
/// </summary>
public sealed class UpdateAgeTests
{
    private static readonly Lazy<ICatalogue> Catalogue = new(CatalogueProvider.LoadEmbeddedCore);

    private static RuleResult Eval(int build, bool server, int daysAfterLast, int ubrAfterLast = 1, int maxDays = 35, string language = "en")
    {
        var entry = BuildLookup.Find(Catalogue.Value.Builds, build, server ? "server" : "client")!;
        var last = entry.Releases[^1];
        var collected = new DateTimeOffset(last.Date.ToDateTime(new TimeOnly(8, 0)), TimeSpan.Zero).AddDays(daysAfterLast);
        var snapshot = (server ? SnapshotBuilder.Server2022Member() : SnapshotBuilder.Windows11Workgroup())
            .Header(m => m with { Build = build, Ubr = last.Ubr + ubrAfterLast, LastBootUtc = collected.AddDays(-1) })
            .CollectedAt(collected).Build();
        var context = EngineHarness.Context(DateOnly.FromDateTime(collected.UtcDateTime), language: language, evaluated: collected, updateMaxDays: maxDays);
        return new Evaluator(null).Evaluate(snapshot, Catalogue.Value, context, null, [Catalogue.Value.Find("LIFE-02")!]).Single();
    }

    [Theory]
    [InlineData(26100, false, 15)]
    [InlineData(26200, false, 0)]
    [InlineData(26100, true, 15)]
    [InlineData(20348, true, 35)]
    public void Neuer_als_der_letzte_Eintrag_ist_hoechstens_so_alt_wie_dieser(int build, bool server, int days)
    {
        var result = Eval(build, server, days);
        Assert.True(result.Status == ResultStatus.Pass, $"{result.Status} {result.ReasonCode} {string.Join(" | ", result.Details ?? [])}");
        Assert.Equal("<=" + days.ToString(CultureInfo.InvariantCulture), result.Actual);
        Assert.Contains(result.Details!, d => d.Contains($"at most {days} days old", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(26100, false, 36)]
    [InlineData(26100, false, 60)]
    [InlineData(20348, true, 60)]
    public void Ist_auch_der_letzte_Eintrag_zu_alt_bleibt_das_Alter_offen(int build, bool server, int days)
    {
        var result = Eval(build, server, days);
        Assert.Equal(ResultStatus.NotCheckable, result.Status);
        Assert.Equal(RglCodesEngine.CatalogueDataMissing, result.ReasonCode);
        // Der Text nennt den letzten bekannten Stand und was zu tun ist, in jeder Sprache
        var date = BuildLookup.Find(Catalogue.Value.Builds, build, server ? "server" : "client")!.Releases[^1].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var language in new[] { "en", "de", "es", "fr", "zh-Hans" })
        {
            var detail = Assert.Single(Eval(build, server, days, language: language).Details!);
            Assert.Contains(date, detail, StringComparison.Ordinal);
            Assert.Contains("Riegel", detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Der_letzte_Eintrag_selbst_wird_wie_bisher_genau_bewertet()
    {
        var pass = Eval(26100, false, 15, ubrAfterLast: 0);
        Assert.Equal((ResultStatus.Pass, "15"), (pass.Status, pass.Actual));
        var fail = Eval(26100, false, 60, ubrAfterLast: 0);
        Assert.Equal((ResultStatus.Fail, "60"), (fail.Status, fail.Actual));
        // Die Grenze ist die Einstellung der Anlage
        Assert.Equal(ResultStatus.Pass, Eval(26100, false, 60, maxDays: 60).Status);
        Assert.Equal(ResultStatus.NotCheckable, Eval(26100, false, 15, maxDays: 14).Status);
    }
}
