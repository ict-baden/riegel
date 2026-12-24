// SPDX-License-Identifier: MIT
using Riegel.Commands.Alerting;
using Riegel.Commands.Parsing;
using Riegel.Core.Model;

namespace Riegel.Commands.Commands;

/// <summary>
/// <c>status --plant &lt;dir&gt; [--plant &lt;dir&gt;…] [--machine &lt;host&gt;…] [--brief] [--critical &lt;list&gt;]
/// [--warning &lt;list&gt;] [--format text|json]</c>: den neuesten Export jedes Rechners mit heutigem Datum, heutiger Anlage und
/// heutigen Registern erneut auswerten, nur im Speicher. Für Anlagen, die lange keinen neuen Export bekommen: <c>import</c>
/// meldet dort „nichts Neues“ und OK, auch wenn inzwischen eine Ausnahme abgelaufen oder eine Maßnahme überfällig ist.
/// Schreibt nie in den Anlagenordner. Exitcodes wie check; standardmäßig warnt, was die Zeit bringt, kritisch ist nichts.
/// </summary>
internal static class StatusCommand
{
    /// <summary>So viele Rechner zugleich, wie bei der Prüfung auf veraltete Läufe.</summary>
    private const int MaxParallel = 4;

    private static readonly OptionSpec[] Options =
    [
        new("--plant", OptionKind.List),
        new("--machine", OptionKind.List, SplitCommas: true),
        new("--brief", OptionKind.Flag),
        new("--critical", OptionKind.Value),
        new("--warning", OptionKind.Value),
        new("--format", OptionKind.Value),
    ];

    public static int Run(CommandContext ctx, IReadOnlyList<string> args)
    {
        var a = ArgumentParser.Parse("status", args, Options);
        a.Exclusive("--brief", "--format");
        var format = a.Choice("--format", "text", "json") ?? "text";
        // Befunde und Verschlechterungen ändern sich nicht von selbst; sie meldet check oder import mit dem neuen Export
        var policy = AlertPolicy.For(AlertMode.Change, a.Value("--critical") is { } c ? AlertTokens.ParseList("--critical", c) : [],
            a.Value("--warning") is { } w ? AlertTokens.ParseList("--warning", w) : null);
        var folders = a.RequiredList("--plant", "<folder>").Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();

        // Eine unlesbare Anlage hält die übrigen nicht auf; der schlechteste Exitcode gilt
        var plants = folders.Select(folder => Check(ctx, folder, a.Values("--machine"), policy)).ToList();
        if (a.Has("--brief")) StatusOutput.Brief(ctx, plants, policy);
        else if (format == "json") StatusOutput.Json(ctx, plants, policy);
        else StatusOutput.Text(ctx, plants, policy);
        return plants.Max(p => p.Outcome.ExitCode);
    }

    private static PlantStatus Check(CommandContext ctx, string folder, IReadOnlyList<string> hosts, AlertPolicy policy)
    {
        var name = Path.GetFileName(folder) is { Length: > 0 } last ? last : folder;
        try
        {
            var plant = ctx.OpenPlant(folder, forWrite: false, "status");
            name = plant.Name;
            PlantHosts.Require(plant, hosts, "--machine");
            var pipeline = new Pipeline(ctx);
            // Ein ausdrücklich genannter Rechner ohne Lauf ist ein Fehler, sonst ist er nur noch nicht erfasst
            var found = (hosts.Count > 0 ? hosts : PlantHosts.Known(plant)).DistinctBy(FileNames.Host, StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToList()
                .AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Min(MaxParallel, Environment.ProcessorCount)).WithCancellation(ctx.Cancel)
                .Select(host => (Host: host, Status: Machine(ctx, pipeline, plant, host, policy, required: hosts.Count > 0))).ToList();
            var machines = found.Select(x => x.Status).OfType<MachineStatus>().ToList();
            if (machines.Count == 0) throw RglCodesCli.Error(RglCodesCli.NoRunsInPlant, plant.Name);
            foreach (var machine in machines)
                if (machine.Error is { } error) Report(ctx, $"{name}, {machine.HostName}", error);
            return PlantStatus.Of(folder, name, machines, [.. found.Where(x => x.Status is null).Select(x => x.Host)], ctx.Services.Registers.Load(plant), policy);
        }
        catch (Exception e) when (CommandApp.IsReported(e))
        {
            var error = Error(e);
            Report(ctx, name, error);
            return PlantStatus.Failed(folder, name, error);
        }
    }

    /// <summary>Neuester Export eines Rechners, heute ausgewertet; null, wenn es noch keinen Lauf gibt.</summary>
    private static MachineStatus? Machine(CommandContext ctx, Pipeline pipeline, Plant plant, string host, AlertPolicy policy, bool required)
    {
        RunInfo? newest = null;
        try
        {
            newest = ctx.Services.Plants.ListRuns(plant, host).LastOrDefault();
            if (newest is null) return required ? throw RglCodesCli.Error(RglCodesCli.NoRuns, host) : null;
            var run = ctx.Services.Plants.LoadRun(plant, newest.Id);
            var today = pipeline.Today(plant, run, policy);
            return new MachineStatus(today.Run.HostName, run.Id, today.Run.CollectedAtUtc, today, null);
        }
        catch (Exception e) when (CommandApp.IsReported(e))
        {
            return new MachineStatus(newest?.HostName ?? host, newest?.Id, newest?.CollectedAtUtc, null, Error(e));
        }
    }

    private static StatusError Error(Exception e)
    {
        var (code, message) = CommandApp.Describe(e);
        return new StatusError(code, message);
    }

    /// <summary>„RGL-nnnn: Anlage, Rechner: Text“ auf stderr, wie jeder Fehler der Befehlszeile.</summary>
    private static void Report(CommandContext ctx, string subject, StatusError error) => ctx.Error(error.Code, $"{subject}: {error.Message}");
}
