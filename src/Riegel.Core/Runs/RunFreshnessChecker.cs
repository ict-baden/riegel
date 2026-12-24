// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Riegel.Core.Evaluation;
using Riegel.Core.Evidence;
using Riegel.Core.Localization;
using Riegel.Core.Model;
using Riegel.Core.Registers;
using Riegel.Core.Services;
using Riegel.Core.Snapshots;

namespace Riegel.Core.Runs;

/// <summary>
/// Vergleicht gespeicherte Läufe mit dem, was die Anlage heute daraus machte (<see cref="RunFreshness"/>). Berichte und
/// Nachweispakete zeigen gespeicherte Läufe; ohne diese Prüfung steht darin eine freigegebene Ausnahme weiter als „nicht
/// erfüllt“, und <c>verify</c> nennt ein echtes Paket abweichend, wenn nach dem Lauf eine Einstellung geändert wurde.
/// <list type="bullet">
/// <item>Register: die heutigen auf die gespeicherten Ergebnisse angewendet – ohne Export, für jede Änderung schnell genug.
/// Sind es noch die des Laufs, am Auswertungstag; sonst am heutigen Tag, weil eine Freigabe erst ab ihrem Datum gilt.</item>
/// <item>Auswertung: anderes Regelwerk, sonst der Export mit den heutigen Einstellungen am Auswertungstag des Laufs neu
/// ausgewertet. Die Antwort hängt nicht von den Registern ab und wird je Lauf und Einstellungen einmal ermittelt.</item>
/// </list>
/// </summary>
internal sealed class RunFreshnessChecker(RiegelServices services) : IRunFreshness
{
    private const int MaxParallel = 4;

    private readonly ConcurrentDictionary<string, bool> _evaluationChanged = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _unredacted = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RunFreshness> Check(Plant p, IReadOnlyList<Run> runs)
    {
        if (runs.Count == 0) return [];
        var registers = services.Registers.Load(p);
        var (catalogue, _) = PlantCatalogue.For(services, p, null, ReadLimits.Default);
        return [.. Each(runs, run => new RunFreshness(run.HostName, run.Id, Differ(run, WithRegisters(p, run, registers)), EvaluationDiffers(run, p, catalogue)))];
    }

    public IReadOnlyList<Run> NotReproducible(Plant p, IReadOnlyList<Run> runs)
    {
        if (runs.Count == 0) return [];
        var current = services.Registers.Load(p);
        var (catalogue, _) = PlantCatalogue.For(services, p, null, ReadLimits.Default);
        return [.. Each(runs, run =>
        {
            if (EvaluationDiffers(run, p, catalogue)) return run;
            var used = run.Registers == current.Hashes ? current : AsUsed(run.Registers, p);
            return used is null || Differ(run, services.Registers.Apply(run.Results, used, p, run.HostName, run.EvaluationDate)) ? run : null;
        }).OfType<Run>()];
    }

    public IReadOnlyList<Run> Unredacted(Plant p, IReadOnlyList<Run> runs) =>
        runs.Count == 0 ? [] : [.. Each(runs, run => _unredacted.GetOrAdd(run.Snapshot.Sha256, _ => HoldsSecrets(p, run)) ? run : null).OfType<Run>()];

    private bool HoldsSecrets(Plant p, Run run)
    {
        // Ein fehlender oder unlesbarer Export kommt auch in kein Nachweispaket
        try
        {
            var export = services.Plants.RunSnapshotPath(p, run);
            return SnapshotRedaction.Redacted(File.ReadAllBytes(export), Path.GetFileName(export), ReadLimits.Default) is not null;
        }
        catch (Exception e) when (e is RiegelException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static List<T> Each<T>(IReadOnlyList<Run> runs, Func<Run, T> check)
    {
        try { return [.. runs.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Min(MaxParallel, Environment.ProcessorCount)).Select(check)]; }
        catch (AggregateException e)
        {
            // Ein Fehler soll seinen RGL-Code behalten, nicht als Sammelausnahme ankommen
            ExceptionDispatchInfo.Throw(e.Flatten().InnerExceptions[0]);
            throw;
        }
    }

    // ---------------------------------------------------------------- Register

    public IReadOnlyList<RuleResult> WithRegisters(Plant p, Run run, RegisterSet current) =>
        services.Registers.Apply(run.Results, current, p, run.HostName, run.Registers == current.Hashes ? run.EvaluationDate : services.Today);

    private static bool Differ(Run run, IReadOnlyList<RuleResult> applied)
    {
        static (string, string, ResultStatus, ResultFlags, string?, string?, string?) Effect(RuleResult r) =>
            (r.RuleSetId, r.RuleId, r.Status, r.Flags & RegisterApplier.FromRegisters, r.ExceptionId, r.TailoringId, r.MeasureId);
        var stored = run.Results.OrderBy(r => r.RuleSetId, StringComparer.Ordinal).ThenBy(r => r.RuleId, StringComparer.Ordinal);
        return !applied.Select(Effect).SequenceEqual(stored.Select(Effect));
    }

    /// <summary>Register in der Fassung des Laufs (aktuelle Datei oder history/), wie sie das Nachweispaket einpackt; fehlt eine, null.</summary>
    private static RegisterSet? AsUsed(RegisterHashes hashes, Plant p)
    {
        if (p.Folder is not { } folder) return null;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (kind, sha) in new[] { (RegisterKind.Exceptions, hashes.Exceptions), (RegisterKind.Tailoring, hashes.Tailoring), (RegisterKind.Measures, hashes.Measures) })
            if (sha.Length > 0 && EvidenceWriter.FindRegister(folder, kind, sha.ToLowerInvariant(), ReadLimits.Default) is { } bytes)
                files[sha.ToLowerInvariant()] = bytes;
        try { return EvidenceVerifier.Registers(hashes, files, p, ReadLimits.Default); }
        catch (RiegelException) { return null; }
    }

    // ---------------------------------------------------------------- Auswertung

    private bool EvaluationDiffers(Run run, Plant p, ICatalogue catalogue)
    {
        if (!string.Equals(run.Catalogue.Sha256, catalogue.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
        if (RunService.IsStale(run.EvaluationDate, run.CollectedAtUtc, p.Settings.StaleDays) != ((run.Flags & RunFlags.StaleSnapshot) != 0)) return true;
        var context = RunService.ContextFor(p, run.HostName, run.EvaluationDate, run.EvaluatedAtUtc, run.ImportedAtUtc, UiLanguage.Fallback);
        // Mit den Ergebnissen: Eine erneute Auswertung im selben Augenblick mit anderer Einstellung behält die Lauf-ID
        var results = Hashes.Sha256Hex(string.Join('\n', run.Results.Select(r => $"{r.RuleId}|{r.Status}|{r.Expected}|{r.Actual}|{r.ReasonCode}")));
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{run.HostName}|{run.Id}|{results}|{catalogue.Sha256}|{context.UpdateMaxDays}|{context.UnusedAccountDays}|{context.EsuCovered}");
        return _evaluationChanged.GetOrAdd(key, _ => Evaluate(run, p, catalogue, context));
    }

    private bool Evaluate(Run run, Plant p, ICatalogue catalogue, EvaluationContext context)
    {
        Snapshot snapshot;
        // Ohne den Export lässt sich nichts sagen – und auch nichts neu auswerten
        try { snapshot = services.Snapshots.Read(services.Plants.RunSnapshotPath(p, run), ReadLimits.Default); }
        catch (Exception e) when (e is RiegelException or IOException or UnauthorizedAccessException) { return false; }
        // Detailtexte stehen in der Sprache der Auswertung: Weichen nur sie ab, die übrigen Sprachen versuchen (wie verify)
        var languages = new[] { UiLanguage.Normalize(CultureInfo.CurrentUICulture.Name), p.Settings.ReportLanguage }.OfType<string>().Concat(UiLanguage.Supported)
            .Where(UiLanguage.Supported.Contains).Distinct(StringComparer.Ordinal);
        foreach (var language in languages)
        {
            var fresh = services.Evaluator.Evaluate(snapshot, catalogue, context with { Language = language });
            if (Differs(run.Results, fresh, details: false)) return true;
            if (!Differs(run.Results, fresh, details: true)) return false;
        }
        return true;
    }

    /// <summary>Weicht die Rohauswertung ab? Was Register und Verlauf beitragen, zählt nicht.</summary>
    private static bool Differs(IReadOnlyList<RuleResult> stored, IReadOnlyList<RuleResult> fresh, bool details)
    {
        if (stored.Count != fresh.Count) return true;
        var now = fresh.ToDictionary(r => (r.RuleSetId, r.RuleId));
        return stored.Any(r => !now.TryGetValue((r.RuleSetId, r.RuleId), out var f) || (details ? !Texts(r).SequenceEqual(Texts(f)) : !SameResult(r, f)));
        static IEnumerable<string> Texts(RuleResult r) => r.Details ?? [];
    }

    private const ResultFlags NotFromEvaluation = RegisterApplier.FromRegisters | EvidenceVerifier.HistoryFlags | ResultFlags.StaleSnapshot;

    private static bool SameResult(RuleResult stored, RuleResult fresh)
    {
        // Eine Ausnahme setzt „nicht erfüllt“ voraus; den Rohstatus eines Zuschnitts kennt der Lauf nicht
        var status = stored.Status == ResultStatus.Exception ? ResultStatus.Fail : stored.Status;
        return (status == ResultStatus.OutOfScope || status == fresh.Status) && stored.Severity == fresh.Severity
            && stored.Expected == fresh.Expected && stored.Actual == fresh.Actual && stored.Source == fresh.Source && stored.SourceDetail == fresh.SourceDetail
            && stored.ReasonCode == fresh.ReasonCode && (stored.Flags & ~NotFromEvaluation) == (fresh.Flags & ~NotFromEvaluation)
            && stored.EvidenceKeys.SequenceEqual(fresh.EvidenceKeys, StringComparer.Ordinal);
    }
}
