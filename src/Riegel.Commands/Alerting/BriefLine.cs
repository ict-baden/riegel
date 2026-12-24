// SPDX-License-Identifier: MIT
using System.Globalization;
using Riegel.Commands.Commands;
using Riegel.Commands.Output;
using Riegel.Commands.Resources;
using Riegel.Core.Model;

namespace Riegel.Commands.Alerting;

/// <summary>
/// Eine Zeile für Icinga/Nagios (O11, <c>check … --brief</c>):
/// <c>RIEGEL WARNING - HMI-01: 0 worse, 3 open (1 high), 1 exception expiring, 1 measure overdue | score=72%;;;0;100
/// open=3 high=1 regressions=0 expiring=1 overdue=1 notcheckable=4</c>.
/// „RIEGEL“, das Statuswort und die Leistungsdaten (nach „|“) sind invariant, der Text dazwischen ist übersetzt.
/// Weitere Teile („1 newly open high“, „incomplete check“ …) erscheinen nur, wenn ihr Token zählt – so erklärt die
/// Zeile jeden Exitcode; das Beispiel aus O11 bleibt Zeichen für Zeichen gleich.
/// </summary>
internal static class BriefLine
{
    public static string Format(RunAssessment a)
    {
        var inv = CultureInfo.InvariantCulture;
        var c = a.Counts;
        int open = a.Open;
        int high = c[AlertToken.High];
        int worse = c[AlertToken.Regression];
        var parts = new List<string>
        {
            Plural.Format("Brief_Worse", worse, inv),
            Plural.Format("Brief_Open", open, inv, Plural.Format("Brief_High", high, inv)),
            Plural.Format("Brief_Expiring", c[AlertToken.Expiring], inv),
            Plural.Format("Brief_Overdue", c[AlertToken.Overdue], inv),
        };
        if (c.Fired(AlertToken.NewHigh)) parts.Add(Plural.Format("Brief_NewHigh", c[AlertToken.NewHigh], inv));
        if (c.Fired(AlertToken.Expired)) parts.Add(Plural.Format("Brief_Expired", c[AlertToken.Expired], inv));
        if (c.Fired(AlertToken.Pending)) parts.Add(Plural.Format("Brief_Pending", c[AlertToken.Pending], inv));
        if (c.Fired(AlertToken.Incomplete)) parts.Add(Resources.CliStrings.Brief_Incomplete);
        if (c.Fired(AlertToken.Stale)) parts.Add(Resources.CliStrings.Brief_Stale);
        if (c.Fired(AlertToken.Clock)) parts.Add(Resources.CliStrings.Brief_Clock);

        var s = a.Run.Summary;
        var score = s.Score is { } value ? value.ToString(inv) + "%" : "U";
        var perf = string.Create(inv,
            $"score={score};;;0;100 open={open} high={high} regressions={worse} expiring={c[AlertToken.Expiring]} overdue={c[AlertToken.Overdue]} notcheckable={s.NotCheckable}");
        return $"RIEGEL {a.Outcome.State} - {Clean(a.Run.HostName)}: {string.Join(", ", parts)} | {perf}";
    }

    /// <summary>
    /// <c>import --brief</c> ohne neue Exporte (alle schon mit Lauf in der Anlage, wiederkehrender Import eines Ordners):
    /// <c>RIEGEL OK - &lt;Anlage&gt;: no new exports (2 already in the plant) | imported=0 skipped=2</c> – sonst bekäme
    /// Icinga/Nagios eine leere Ausgabe (unabhängige Prüfung vom 2026-10-20).
    /// </summary>
    public static string NothingNew(string plant, int skipped)
    {
        var inv = CultureInfo.InvariantCulture;
        return string.Create(inv, $"RIEGEL OK - {Clean(plant)}: {Plural.Format("Brief_NothingNew", skipped, inv)} | imported=0 skipped={skipped}");
    }

    /// <summary>
    /// <c>status --brief</c>, eine Zeile je Anlage: <c>RIEGEL WARNING - Linie 7: 1 exception expired, 1 measure overdue, 2 snapshots stale |
    /// machines=6 expired=1 expiring=0 pending=0 overdue=1 stale=2 incomplete=0 clock=0 unknown=0</c>. Im Text steht alles, was größer
    /// 0 ist, auch wenn es nicht auf den Listen steht; Befunde (<c>high</c> …) nur, wenn sie gewählt sind.
    /// </summary>
    public static string Format(PlantStatus p, AlertPolicy policy)
    {
        if (p.Error is { } error) return Unknown(p.Name, error.Code, error.Message);
        var inv = CultureInfo.InvariantCulture;
        var c = p.Counts;
        var findings = AlertTokens.All.Where(t => AlertTokens.IsFinding(t) && (policy.Critical.Contains(t) || policy.Warning.Contains(t))).ToList();
        var missing = p.NotEvaluated.Select(m => m.HostName).ToList();
        var parts = new List<string>();
        if (missing.Count > 0) parts.Add(Plural.Format("Brief_NotEvaluated", missing.Count, inv, CheckOutput.Ids(missing)));
        parts.AddRange(findings.Concat(StatusTokens).Where(c.Fired).Select(t => Part(t, c[t], inv)));
        if (p.WithoutSnapshot.Count > 0) parts.Add(Plural.Format("Brief_WithoutSnapshot", p.WithoutSnapshot.Count, inv));
        if (parts.Count == 0) parts.Add(CliStrings.Brief_NothingDue);
        var perf = string.Join(' ', new[] { string.Create(inv, $"machines={p.Machines.Count}") }
            .Concat(StatusTokens.Select(t => string.Create(inv, $"{AlertTokens.Name(t)}={c[t]}"))).Append(string.Create(inv, $"unknown={missing.Count}"))
            .Concat(findings.Select(t => string.Create(inv, $"{AlertTokens.Name(t)}={c[t]}"))));
        return $"RIEGEL {p.Outcome.State} - {Clean(p.Name)}: {Clean(string.Join(", ", parts))} | {perf}";
    }

    /// <summary>Tokens, die status immer zählt, in der Reihenfolge der Leistungsdaten.</summary>
    private static readonly AlertToken[] StatusTokens =
        [AlertToken.Expired, AlertToken.Expiring, AlertToken.Pending, AlertToken.Overdue, AlertToken.Stale, AlertToken.Incomplete, AlertToken.Clock];

    /// <summary>Ein Token der ganzen Anlage mit Anzahl in Worten („2 snapshots stale“).</summary>
    public static string Part(AlertToken token, int count, CultureInfo numbers) => token switch
    {
        AlertToken.Regression => Plural.Format("Brief_Worse", count, numbers),
        AlertToken.High => Plural.Format("Brief_Open", count, numbers, CommandContext.SeverityName(Severity.High)),
        AlertToken.Medium => Plural.Format("Brief_Open", count, numbers, CommandContext.SeverityName(Severity.Medium)),
        AlertToken.Low => Plural.Format("Brief_Open", count, numbers, CommandContext.SeverityName(Severity.Low)),
        AlertToken.Stale => Plural.Format("Brief_StaleSnapshots", count, numbers),
        AlertToken.Incomplete => Plural.Format("Brief_IncompleteChecks", count, numbers),
        AlertToken.Clock => Plural.Format("Brief_ClocksSuspect", count, numbers),
        _ => Plural.Format("Brief_" + token, count, numbers), // NewHigh, Expired, Expiring, Pending, Overdue
    };

    /// <summary>Zeile bei einem Fehler (Exitcode 3): <c>RIEGEL UNKNOWN - &lt;Gegenstand&gt;: RGL-nnnn: Text</c>.</summary>
    public static string Unknown(string subject, string code, string message) =>
        $"RIEGEL UNKNOWN - {Clean(subject)}: {code}: {Clean(message)}";

    /// <summary>„|“ leitet bei Icinga die Leistungsdaten ein und hat im Text nichts zu suchen, ein Umbruch begänne eine neue Zeile.</summary>
    private static string Clean(string text) => TerminalText.Value(text).Replace('|', '/');
}
