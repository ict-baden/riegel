// SPDX-License-Identifier: MIT
using System.Text.Json;
using Riegel.Core.About;
using Riegel.Core.Comparison;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Plants;
using Riegel.Core.Services;
using Riegel.Core.Snapshots;

namespace Riegel.Core.Runs;

/// <summary>
/// Auswerten und speichern (spec 2.7, 2.8, 7.6): Export lesen, Fakten ableiten, Regeln auswerten, Register anwenden,
/// mit dem vorigen Lauf (bzw. dem freigegebenen Stand) vergleichen, Flags der Zeitbasis setzen, werten, speichern.
/// <list type="bullet">
/// <item>Vorheriger Lauf = neuester Lauf eines anderen Exports mit CollectedAtUtc &lt; dem eigenen; derselbe Export
/// erneut ausgewertet ergibt <c>reEvaluationOf</c> (kein neuer Stand).</item>
/// <item>Regression: Vergleichsbasis pass, exception, notApplicable oder outOfScope, jetzt fail – außer die Basis war
/// exception und nur deren Ausnahme ist abgelaufen. Regel ohne Ergebnis in der Basis: <c>NewRule</c>.</item>
/// <item>Lauf-Flags: StaleSnapshot (staleDays), ClockSuspect, MachineIdentityChanged, Incomplete (&lt; 90 % prüfbar
/// oder ohne Admin), DomainController.</item>
/// </list>
/// Gleiche Eingaben und gleiche Uhr ergeben eine bytegleiche results.json.
/// </summary>
internal sealed class RunService(RiegelServices services, IEvaluator? evaluator = null) : IRunService
{
    /// <summary>Unter diesem Prüfumfang (Prozent) gilt ein Lauf als unvollständig (spec 2.4 Punkt 9).</summary>
    public const int IncompleteBelow = 90;

    /// <summary>Weiter rückt die Auswertungszeit nicht nach: Ein Lauf aus der Zukunft kommt von einer falsch gestellten Uhr.</summary>
    private static readonly TimeSpan MaxClockStep = TimeSpan.FromHours(1);

    private IEvaluator Evaluator => evaluator ?? services.Evaluator;

    public Run EvaluateAndStore(Plant p, string snapshotPath, RunOptions o)
    {
        if (o.Store && p.ReadOnly) throw RglCodesWorkflow.Error(RglCodesWorkflow.ReadOnlyPlant);
        var limits = o.Limits ?? ReadLimits.Default;
        var folder = p.Folder;
        bool store = o.Store && folder is not null;
        Snapshot snapshot;
        FileRef reference;
        if (Directory.Exists(snapshotPath))
        {
            // Bordmittel-Paket: als Export gespeichert, das Paket selbst nie
            snapshot = services.Snapshots.FromBuiltinBundle(snapshotPath, limits);
            var bytes = RiegelJson.SerializeToUtf8Bytes(snapshot);
            var path = store ? PlantFiles.StoreSnapshot(folder!, snapshot, bytes, gzip: false, limits) : null;
            reference = new FileRef(path is null ? SnapshotFile.FileName(snapshot.Machine.HostName, snapshot.CollectedAtUtc) : PlantFiles.Relative(folder!, path)!,
                Hashes.Sha256Hex(bytes));
        }
        else
        {
            snapshot = services.Snapshots.Read(snapshotPath, limits);
            var sha = Hashes.Sha256File(snapshotPath);
            var inside = folder is null ? null : PlantFiles.Relative(folder, snapshotPath);
            if (store)
            {
                // Rohdaten mit Geheimnissen: Der Lauf gehört zur geschwärzten Fassung, auch wenn der Export schon ungeschwärzt
                // in der Anlage liegt (abgelegt von einer älteren Version; die Datei bleibt, frühere Läufe verweisen auf sie)
                var content = File.ReadAllBytes(snapshotPath);
                var redacted = SnapshotRedaction.Redacted(content, Path.GetFileName(snapshotPath), limits);
                if (inside is null || redacted is not null)
                {
                    var stored = PlantFiles.StoreSnapshot(folder!, snapshot, redacted ?? content,
                        redacted is null && snapshotPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase), limits);
                    inside = PlantFiles.Relative(folder!, stored);
                    if (redacted is not null) (snapshot, sha) = (services.Snapshots.Read(stored, limits), Hashes.Sha256Hex(redacted));
                }
            }
            reference = new FileRef(inside ?? Path.GetFileName(snapshotPath), sha);
        }
        var run = Evaluate(snapshot, o with { Plant = p }, reference, limits, store);
        if (store) services.Plants.SaveRun(p, run);
        return run;
    }

    public Run EvaluateOnly(Snapshot s, RunOptions o) =>
        Evaluate(s, o, new FileRef("", Hashes.Sha256Hex(RiegelJson.SerializeToUtf8Bytes(s))), o.Limits ?? ReadLimits.Default, store: false);

    /// <summary>Was die Auswertung eines Rechners aus der Anlage braucht (auch für <see cref="RunFreshnessChecker"/>).</summary>
    internal static EvaluationContext ContextFor(Plant? plant, string host, DateOnly date, DateTimeOffset now, DateTimeOffset? importedAtUtc, string language)
    {
        var settings = plant?.Settings ?? PlantSettings.Default;
        var machine = plant?.Machines.FirstOrDefault(m => string.Equals(m.HostName, host, StringComparison.OrdinalIgnoreCase));
        return new EvaluationContext(date, now, importedAtUtc, settings.UpdateMaxDays, settings.UnusedAccountDays, machine?.EsuCovered ?? false, language);
    }

    /// <summary>Erfassung am Auswertungstag älter als staleDays?</summary>
    internal static bool IsStale(DateOnly date, DateTimeOffset collectedAtUtc, int staleDays) =>
        date.DayNumber - DateOnly.FromDateTime(collectedAtUtc.UtcDateTime).DayNumber > staleDays;

    private Run Evaluate(Snapshot s, RunOptions o, FileRef snapshotRef, ReadLimits limits, bool store)
    {
        var plant = o.Plant;
        var settings = plant?.Settings ?? PlantSettings.Default;
        var now = services.Clock.GetUtcNow();
        var date = o.EvaluationDate ?? DateOnly.FromDateTime(now.UtcDateTime);
        var host = s.Machine.HostName;
        var (catalogue, baselines) = PlantCatalogue.For(services, plant, o.Catalogue, limits);
        var registers = o.Registers ?? (plant?.Folder is not null ? services.Registers.Load(plant) : null);
        var hashes = registers?.Hashes ?? RegisterHashes.Empty;
        var id = RunIds.Create(now, snapshotRef.Sha256, catalogue.Sha256, hashes);
        var known = plant?.Folder is null ? [] : services.Plants.ListRuns(plant, host);
        // Ungeschwärzt und geschwärzt abgelegt hat derselbe Export verschiedene Prüfsummen; je Rechner gibt es einen je Zeitpunkt
        bool SameExport(RunInfo r) => r.SnapshotSha256 == snapshotRef.Sha256 || r.CollectedAtUtc == s.CollectedAtUtc;
        // Zwei Auswertungen desselben Exports im selben Augenblick (Skript, feste Uhr der Demo): Die neue muss auch als
        // neueste gelten, sonst entschiede die Prüfziffer der ID. Gleiche Eingaben ergeben weiter denselben Lauf.
        if (store && known.LastOrDefault(SameExport) is { } last && last.Id != id
            && last.EvaluatedAtUtc >= now && last.EvaluatedAtUtc - now < MaxClockStep)
        {
            now = last.EvaluatedAtUtc.AddSeconds(1);
            id = RunIds.Create(now, snapshotRef.Sha256, catalogue.Sha256, hashes);
        }
        var context = ContextFor(plant, host, date, now, o.ImportedAtUtc, o.Language);

        var facts = services.Facts.Derive(s, catalogue);
        var raw = Evaluator.Evaluate(s, catalogue, context);
        IReadOnlyList<RuleResult> results = plant is not null && registers is not null
            ? services.Registers.Apply(raw, registers, plant, host, date)
            : [.. raw.OrderBy(x => x.RuleSetId, StringComparer.Ordinal).ThenBy(x => x.RuleId, StringComparer.Ordinal)];

        // Vorheriger Lauf, erneute Auswertung, freigegebener Stand
        string? reEvaluationOf = null;
        Run? previous = null, approvedRun = null;
        ApprovedState? approved = null;
        if (plant?.Folder is not null)
        {
            var runs = known.Where(r => r.Id != id).ToList();
            var original = runs.Where(SameExport)
                .OrderBy(r => r.EvaluatedAtUtc).ThenBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault();
            reEvaluationOf = original is null ? null : original.ReEvaluationOf ?? original.Id;
            var previousInfo = runs.Where(r => !SameExport(r) && r.CollectedAtUtc <= s.CollectedAtUtc)
                .OrderBy(r => r.CollectedAtUtc).ThenBy(r => r.EvaluatedAtUtc).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
            previous = previousInfo is null ? null : services.Plants.LoadRun(plant, previousInfo.Id);
            approved = services.Plants.LoadApproved(plant, host);
            approvedRun = approved is null ? null : TryLoadRun(plant, approved.RunId);
        }
        var basis = previous ?? approvedRun;
        results = MarkChanges(results, basis);

        bool stale = IsStale(date, s.CollectedAtUtc, settings.StaleDays);
        if (stale) results = [.. results.Select(x => x.Status is ResultStatus.Pass or ResultStatus.Fail or ResultStatus.Exception
            ? x with { Flags = x.Flags | ResultFlags.StaleSnapshot } : x)];

        bool isDc = s.Machine.DomainRole is 4 or 5;
        var (summary, categories) = services.Scoring.Score(results, catalogue, basis, isDc);

        var flags = RunFlags.None;
        if (stale) flags |= RunFlags.StaleSnapshot;
        // dieselbe Uhrprüfung wie die Auswertung (nächstniedrigere UBR, ein Tag Spielraum, Fakten statt nur Kopf):
        // Lauf-Flag und Kennzeichen der Ergebnisse dürfen sich im Nachweis nicht widersprechen
        if (EvaluationClock.IsSuspect(s, catalogue, context) || results.Any(x => (x.Flags & ResultFlags.ClockSuspect) != 0)) flags |= RunFlags.ClockSuspect;
        if (basis is not null && plant?.Folder is { } folder && BasisSnapshot(folder, basis, limits) is { } before &&
            RunComparer.GuidChanged(before.Machine.MachineGuid, s.Machine.MachineGuid))
            flags |= RunFlags.MachineIdentityChanged;
        if (summary.CheckedShare < IncompleteBelow || !s.IsAdmin) flags |= RunFlags.Incomplete;
        if (isDc) flags |= RunFlags.DomainController;

        return new Run(SchemaIds.Run, id, host, now, date, s.CollectedAtUtc, o.ImportedAtUtc, snapshotRef, AppInfo.Tool(),
            new CatalogueRef(catalogue.Id, catalogue.Version, catalogue.ReleasedOn, catalogue.Sha256),
            [.. baselines.OrderBy(b => b.Id, StringComparer.Ordinal)], hashes, s.IsAdmin, s.Options, results, summary, categories,
            new SortedDictionary<string, JsonElement>(facts.ToDictionary(), StringComparer.Ordinal), previous?.Id, approved?.RunId,
            reEvaluationOf, flags);
    }

    /// <summary>Regression und NewRule gegenüber der Vergleichsbasis (spec 2.7).</summary>
    internal static IReadOnlyList<RuleResult> MarkChanges(IReadOnlyList<RuleResult> results, Run? basis)
    {
        var cleaned = results.Select(x => x with { Flags = x.Flags & ~(ResultFlags.Regression | ResultFlags.NewRule) });
        if (basis is null) return [.. cleaned];
        var before = basis.Results.GroupBy(x => (x.RuleSetId, x.RuleId)).ToDictionary(g => g.Key, g => g.First().Status);
        return
        [
            .. cleaned.Select(x =>
            {
                if (!before.TryGetValue((x.RuleSetId, x.RuleId), out var old)) return x with { Flags = x.Flags | ResultFlags.NewRule };
                // Nur wo die Ausnahme den Befund bisher trug, ist ihr Ablauf keine Verschlechterung: War die Regel erfüllt,
                // hat sich der Rechner geändert – auch wenn im Register noch eine abgelaufene Ausnahme steht
                bool regression = x.Status == ResultStatus.Fail &&
                    (old is ResultStatus.Pass or ResultStatus.NotApplicable or ResultStatus.OutOfScope ||
                     (old == ResultStatus.Exception && (x.Flags & ResultFlags.ExceptionExpired) == 0));
                return regression ? x with { Flags = x.Flags | ResultFlags.Regression } : x;
            }),
        ];
    }

    private Run? TryLoadRun(Plant plant, string runId)
    {
        try { return services.Plants.LoadRun(plant, runId); }
        catch (RiegelException) { return null; }
    }

    private Snapshot? BasisSnapshot(string folder, Run basis, ReadLimits limits)
    {
        // Nur ein geprüfter Export im Anlagenordner, der zum Lauf passt; sonst gilt er als fehlend
        try { return services.Snapshots.Read(PlantFiles.RunSnapshot(folder, basis), limits); }
        catch (RiegelException) { return null; }
    }
}
