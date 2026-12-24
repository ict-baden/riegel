// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.Json;
using Riegel.Commands.Alerting;
using Riegel.Commands.Output;
using Riegel.Commands.Resources;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;

namespace Riegel.Commands.Commands;

/// <summary>Ausgabe von <c>status</c>: Text je Anlage (übersetzt), JSON (invariant) oder eine Icinga-Zeile je Anlage.</summary>
internal static class StatusOutput
{
    /// <summary>Eine Zeile je Anlage, die schlechteste zuerst (Icinga zeigt die erste Zeile als Status).</summary>
    public static void Brief(CommandContext ctx, IReadOnlyList<PlantStatus> plants, AlertPolicy policy)
    {
        foreach (var p in plants.OrderByDescending(p => p.Outcome.ExitCode).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            ctx.Line(BriefLine.Format(p, policy));
    }

    public static void Text(CommandContext ctx, IReadOnlyList<PlantStatus> plants, AlertPolicy policy)
    {
        foreach (var p in plants)
        {
            ctx.Line(CliStrings.Cli_CheckHost, p.Name, p.Folder);
            var c = p.Counts;
            if (p.Machines.Where(m => m.Assessment is not null).MinBy(m => m.CollectedAtUtc) is { } oldest)
            {
                int evaluated = p.Machines.Count(m => m.Assessment is not null);
                ctx.Line(CliStrings.Cli_StatusMachines, Plural.Text("Cli_CountMachines", evaluated, CommandContext.N(evaluated)), Date(oldest), oldest.HostName);
                ctx.Line(CliStrings.Cli_CheckRegisters, CommandContext.N(c[AlertToken.Expiring]), CommandContext.N(c[AlertToken.Expired]),
                    CommandContext.N(c[AlertToken.Pending]), CommandContext.N(c[AlertToken.Overdue]));
            }
            var fired = p.Outcome.FiredCritical.Concat(p.Outcome.FiredWarning).ToList();
            foreach (var token in fired)
            {
                ctx.Line("  " + BriefLine.Part(token, c[token], CultureInfo.CurrentCulture)); // dieselben Worte wie in der Icinga-Zeile
                foreach (var entry in p.Entries.Where(e => e.Token == token)) ctx.Line(Entry(entry, p));
            }
            if (p.NotEvaluated.ToList() is { Count: > 0 } missing) ctx.Line(CliStrings.Cli_StatusNotEvaluated, CheckOutput.Ids(missing.Select(m => m.HostName)));
            if (p.WithoutSnapshot.Count > 0) ctx.Line(CliStrings.Cli_StatusWithoutSnapshot, CheckOutput.Ids(p.WithoutSnapshot));
            int exit = p.Outcome.ExitCode;
            if (fired.Count > 0) ctx.Line(CliStrings.Cli_CheckResult, CheckOutput.StateName(exit), exit, string.Join(", ", fired.Select(AlertTokens.Name)));
            else ctx.Line(CliStrings.Cli_CheckResultOk, CheckOutput.StateName(exit), exit);
            ctx.Line();
        }
        ctx.Line(CliStrings.Cli_StatusPolicy, CheckOutput.Tokens(policy.Critical), CheckOutput.Tokens(policy.Warning));
        int worst = plants.Max(p => p.Outcome.ExitCode);
        if (plants.Count > 1) ctx.Line(CliStrings.Cli_StatusOverall, CheckOutput.StateName(worst), worst);
    }

    private static string Entry(StatusEntry e, PlantStatus plant)
    {
        var machines = CheckOutput.Ids(e.Machines);
        if (e.RuleId is not null)
        {
            if (e.Id is null) return CommandContext.F(CliStrings.Cli_StatusRule, e.RuleId, machines);
            var date = e.Date is { } d ? CommandContext.D(d) : "–";
            return e.Token switch
            {
                AlertToken.Pending => CommandContext.F(CliStrings.Cli_StatusEntry, e.Id, e.RuleId, machines),
                AlertToken.Overdue => CommandContext.F(CliStrings.Cli_StatusDue, e.Id, e.RuleId, machines, date),
                _ => CommandContext.F(CliStrings.Cli_StatusReview, e.Id, e.RuleId, machines, date),
            };
        }
        var machine = plant.Machines.First(m => string.Equals(m.HostName, e.Machines[0], StringComparison.OrdinalIgnoreCase));
        var run = machine.Assessment!.Run;
        return e.Token switch
        {
            AlertToken.Incomplete => CommandContext.F(run.IsAdmin ? CliStrings.Cli_StatusIncomplete : CliStrings.Cli_StatusNotAdmin, machine.HostName, CommandContext.N(run.Summary.CheckedShare)),
            AlertToken.Clock => CommandContext.F(CliStrings.Cli_StatusClock, machine.HostName, CommandContext.T(run.CollectedAtUtc)),
            _ => Plural.Text("Cli_StatusAge", machine.AgeDays ?? 0, machine.HostName, CommandContext.N(machine.AgeDays ?? 0), Date(machine)),
        };
    }

    private static string Date(MachineStatus m) => m.CollectedAtUtc is { } at ? CommandContext.D(DateOnly.FromDateTime(at.UtcDateTime)) : "–";

    public static void Json(CommandContext ctx, IReadOnlyList<PlantStatus> plants, AlertPolicy policy)
    {
        int exit = plants.Max(p => p.Outcome.ExitCode);
        JsonOutput.Write(ctx.Out, w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", "riegel.cli.status/1");
            w.WriteString("status", JsonOutput.Status(exit));
            w.WriteNumber("exitCode", exit);
            w.WriteString("today", FileNames.Date(ctx.Services.Today));
            w.WriteStartObject("alert");
            JsonOutput.Strings(w, "critical", policy.Critical.Select(AlertTokens.Name));
            JsonOutput.Strings(w, "warning", policy.Warning.Select(AlertTokens.Name));
            w.WriteEndObject();
            w.WriteStartArray("plants");
            foreach (var p in plants) Plant(w, p);
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    private static void Plant(Utf8JsonWriter w, PlantStatus p)
    {
        w.WriteStartObject();
        w.WriteString("name", p.Name);
        w.WriteString("folder", p.Folder);
        w.WriteString("status", JsonOutput.Status(p.Outcome.ExitCode));
        w.WriteNumber("exitCode", p.Outcome.ExitCode);
        JsonOutput.Strings(w, "firedCritical", p.Outcome.FiredCritical.Select(AlertTokens.Name));
        JsonOutput.Strings(w, "firedWarning", p.Outcome.FiredWarning.Select(AlertTokens.Name));
        if (p.Error is null) Tokens(w, p.Counts);
        else w.WriteNull("tokens");
        w.WriteStartArray("machines");
        foreach (var m in p.Machines)
        {
            w.WriteStartObject();
            w.WriteString("host", m.HostName);
            JsonOutput.StringOrNull(w, "runId", m.RunId);
            JsonOutput.StringOrNull(w, "collectedAtUtc", m.CollectedAtUtc is { } at ? UtcDateTimeOffsetConverter.Format(at) : null);
            if (m.AgeDays is { } age) w.WriteNumber("ageDays", age);
            else w.WriteNull("ageDays");
            if (m.Assessment is { } a) Tokens(w, a.Counts);
            else w.WriteNull("tokens");
            Error(w, m.Error);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        JsonOutput.Strings(w, "withoutSnapshot", p.WithoutSnapshot);
        w.WriteStartArray("entries");
        foreach (var e in p.Entries)
        {
            w.WriteStartObject();
            w.WriteString("token", AlertTokens.Name(e.Token));
            JsonOutput.StringOrNull(w, "id", e.Id);
            JsonOutput.StringOrNull(w, "ruleId", e.RuleId);
            JsonOutput.StringOrNull(w, "severity", e.Severity?.ToString().ToLowerInvariant());
            JsonOutput.Strings(w, "machines", e.Machines);
            JsonOutput.StringOrNull(w, "date", e.Date is { } d ? FileNames.Date(d) : null);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        Error(w, p.Error);
        w.WriteEndObject();
    }

    private static void Tokens(Utf8JsonWriter w, TokenCounts counts)
    {
        w.WriteStartObject("tokens");
        foreach (var (token, count) in counts.Items) w.WriteNumber(AlertTokens.Name(token), count);
        w.WriteEndObject();
    }

    private static void Error(Utf8JsonWriter w, StatusError? error)
    {
        if (error is null)
        {
            w.WriteNull("error");
            return;
        }
        w.WriteStartObject("error");
        w.WriteString("code", error.Code);
        w.WriteString("message", error.Message);
        w.WriteEndObject();
    }
}
