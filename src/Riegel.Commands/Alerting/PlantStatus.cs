// SPDX-License-Identifier: MIT
using Riegel.Core.Model;

namespace Riegel.Commands.Alerting;

/// <summary>Ein Fehler mit RGL-Code, der eine Anlage oder einen Rechner betrifft und die übrigen nicht aufhält.</summary>
internal sealed record StatusError(string Code, string Message);

/// <summary>Ein Rechner in <c>status</c>: sein neuester Export, heute ausgewertet, oder der Grund, warum das nicht ging.</summary>
/// <param name="RunId">Neuester gespeicherter Lauf; die heutige Auswertung steht nur im Speicher.</param>
internal sealed record MachineStatus(string HostName, string? RunId, DateTimeOffset? CollectedAtUtc, RunAssessment? Assessment, StatusError? Error)
{
    /// <summary>Alter des Exports am Auswertungstag in Tagen, wie es auch staleDays zählt; negativ bei einer Uhr in der Zukunft.</summary>
    public int? AgeDays => Assessment is { Run: var run } ? run.EvaluationDate.DayNumber - DateOnly.FromDateTime(run.CollectedAtUtc.UtcDateTime).DayNumber : null;
}

/// <summary>Was zu einem Token vorliegt: ein Registereintrag, eine Regel oder ein Rechner.</summary>
/// <param name="Id">EX-, TL- oder M-Nummer; null, wenn das Token aus Befunden oder vom Rechner kommt.</param>
/// <param name="Machines">Betroffene Rechner.</param>
/// <param name="Date">Prüftermin der Freigabe oder Fälligkeit der Maßnahme.</param>
internal sealed record StatusEntry(AlertToken Token, string? Id, string? RuleId, Severity? Severity, IReadOnlyList<string> Machines, DateOnly? Date);

/// <summary>
/// Stand einer Anlage am heutigen Tag (<c>status</c>). Die Tokens sind die von check; gezählt wird aber für die Anlage: ein
/// Registereintrag einmal, auch wenn er auf vielen Rechnern gilt, <c>incomplete</c>, <c>stale</c> und <c>clock</c> je Rechner,
/// Befunde wie bei check je Rechner und Regel.
/// </summary>
/// <param name="WithoutSnapshot">Rechner der Anlage, zu denen es noch keinen Lauf gibt; ohne Einfluss auf den Exitcode.</param>
/// <param name="Error">Die ganze Anlage ließ sich nicht auswerten.</param>
internal sealed record PlantStatus(string Folder, string Name, IReadOnlyList<MachineStatus> Machines, IReadOnlyList<string> WithoutSnapshot,
    TokenCounts Counts, IReadOnlyList<StatusEntry> Entries, AlertOutcome Outcome, StatusError? Error)
{
    public IEnumerable<MachineStatus> NotEvaluated => Machines.Where(m => m.Error is not null);

    public static PlantStatus Failed(string folder, string name, StatusError error) =>
        new(folder, name, [], [], new TokenCounts(), [], AlertOutcome.Unknown, error);

    /// <param name="registers">Zum Nachschlagen der Termine; welcher Eintrag wirkt, steht in den Ergebnissen.</param>
    public static PlantStatus Of(string folder, string name, IReadOnlyList<MachineStatus> machines, IReadOnlyList<string> withoutSnapshot,
        RegisterSet registers, AlertPolicy policy)
    {
        var assessments = machines.Select(m => m.Assessment).OfType<RunAssessment>().ToList();
        var counts = new TokenCounts();
        var entries = new List<StatusEntry>();
        foreach (var token in AlertTokens.All)
        {
            var found = Find(token, assessments, registers);
            counts[token] = AlertTokens.IsFinding(token) ? assessments.Sum(a => a.Counts[token]) : found.Count;
            entries.AddRange(found);
        }
        var outcome = policy.Evaluate(counts);
        // Ein Rechner ohne Auswertung kann alles verbergen: UNKNOWN, wie bei check mit einem unlesbaren Export
        if (machines.Any(m => m.Error is not null)) outcome = outcome with { ExitCode = CommandApp.Unknown };
        return new PlantStatus(folder, name, machines, withoutSnapshot, counts, entries, outcome, null);
    }

    private static List<StatusEntry> Find(AlertToken token, IReadOnlyList<RunAssessment> assessments, RegisterSet registers)
    {
        List<StatusEntry> Rules(Func<RunAssessment, IEnumerable<(string RuleId, Severity Severity)>> rules) =>
        [
            .. assessments.SelectMany(a => rules(a).Select(r => (Rule: r, Host: a.Run.HostName))).GroupBy(x => x.Rule.RuleId, StringComparer.Ordinal)
                .Select(g => new StatusEntry(token, null, g.Key, g.First().Rule.Severity, Hosts(g.Select(x => x.Host)), null))
                .OrderByDescending(e => e.Severity).ThenBy(e => e.RuleId, StringComparer.Ordinal),
        ];
        List<StatusEntry> Open(Severity severity) =>
            Rules(a => a.Run.Results.Where(r => r.Status == ResultStatus.Fail && r.Severity == severity).Select(r => (r.RuleId, r.Severity)));
        List<StatusEntry> Machines() =>
        [
            .. assessments.Where(a => a.Counts.Fired(token)).OrderBy(a => a.Run.CollectedAtUtc).ThenBy(a => a.Run.HostName, StringComparer.OrdinalIgnoreCase)
                .Select(a => new StatusEntry(token, null, null, null, [a.Run.HostName], null)),
        ];
        // Registereinträge: der wirksame Eintrag steht am Ergebnis
        List<StatusEntry> Register(ResultFlags flags, Func<RuleResult, string?> id, Func<string, DateOnly?> date) =>
        [
            .. assessments.SelectMany(a => a.Run.Results.Where(r => (r.Flags & flags) != 0 && id(r) is not null).Select(r => (Result: r, Host: a.Run.HostName)))
                .GroupBy(x => id(x.Result)!, StringComparer.OrdinalIgnoreCase)
                .Select(g => new StatusEntry(token, g.Key, g.First().Result.RuleId, g.First().Result.Severity, Hosts(g.Select(x => x.Host)), date(g.Key)))
                .OrderBy(e => e.Date ?? DateOnly.MaxValue).ThenBy(e => e.Id, StringComparer.Ordinal),
        ];
        DateOnly? Review(string id) => registers.Exceptions.Exceptions.FirstOrDefault(e => Same(e.Id, id))?.Approval.ReviewBy;

        return token switch
        {
            AlertToken.Regression => Rules(a => a.Regressions.Select(r => (r.RuleId, r.Severity))),
            AlertToken.NewHigh => Rules(a => a.NewHigh.Select(r => (r.RuleId, r.Severity))),
            AlertToken.High => Open(Severity.High),
            AlertToken.Medium => Open(Severity.Medium),
            AlertToken.Low => Open(Severity.Low),
            AlertToken.Expired => Register(ResultFlags.ExceptionExpired, r => r.ExceptionId, Review),
            AlertToken.Expiring => Register(ResultFlags.ExceptionExpiring, r => r.ExceptionId, Review),
            AlertToken.Pending =>
            [
                .. Register(ResultFlags.ExceptionPending | ResultFlags.ExceptionChangedAfterApproval, r => r.ExceptionId, _ => null),
                .. Register(ResultFlags.TailoringPending, r => r.TailoringId, _ => null),
            ],
            AlertToken.Overdue => Register(ResultFlags.MeasureOverdue, r => r.MeasureId,
                id => registers.Measures.Measures.FirstOrDefault(m => Same(m.Id, id))?.DueDate),
            _ => Machines(),
        };
    }

    private static List<string> Hosts(IEnumerable<string> hosts) =>
        [.. hosts.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
