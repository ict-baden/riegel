// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Core.Scoring;

namespace Riegel.Core.ReportBuilding;

/// <summary>
/// „Fehlende Bereiche“ einer unvollständigen Prüfung: Kategorien mit nicht prüfbaren Regeln des eigenen Katalogs, die
/// häufigsten zuerst. Eine Berechnung für Anlagenbericht, Übersicht und Rechnerbericht.
/// </summary>
internal static class MissingAreas
{
    /// <summary>Auf der einen Seite der Übersicht stehen nur so viele.</summary>
    public const int SummaryMax = 5;

    public static IReadOnlyList<string> Of(IEnumerable<(RuleResult Result, string Category)> results, int max = int.MaxValue) =>
    [
        .. results.Where(x => x.Result.RuleSetId == ScoreCalculator.OwnRuleSet && x.Result.Status == ResultStatus.NotCheckable)
            .GroupBy(x => x.Category)
            .OrderByDescending(g => g.Count()).ThenBy(g => ReportDataBuilder.IndexOf(g.Key))
            .Select(g => g.Key).Take(max),
    ];

    /// <summary>Über mehrere Läufe: die unvollständigen, sonst (nur zusammen unter der Grenze) alle.</summary>
    public static IReadOnlyList<string> Of(IReadOnlyList<(Run Run, ICatalogue Catalogue)> runs, int max = int.MaxValue)
    {
        var affected = runs.Where(x => (x.Run.Flags & RunFlags.Incomplete) != 0).ToList();
        return Of((affected.Count > 0 ? affected : runs).SelectMany(x => x.Run.Results.Select(r => (r, ScoreCalculator.CategoryOf(r, x.Catalogue)))), max);
    }
}
