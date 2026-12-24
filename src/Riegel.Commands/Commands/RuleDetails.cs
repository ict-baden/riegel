// SPDX-License-Identifier: MIT
using Riegel.Commands.Resources;
using Riegel.Core.Model;

namespace Riegel.Commands.Commands;

/// <summary>
/// <c>check --details</c>, <c>import --details</c>: jede offene Regel mit Soll und Ist, jede nicht prüfbare mit dem Grund, beide
/// Listen vollständig. Die Ausgabe enthält Konfigurationswerte des Rechners und ist damit so vertraulich wie der Export;
/// geschwärzte Werte sind es auch hier, weil sie schon aus der Auswertung so kommen.
/// </summary>
internal static class RuleDetails
{
    /// <summary>Längere Werte (Listen, Zertifikate …) werden gekürzt; ganz stehen sie in JSON und im Bericht.</summary>
    internal const int MaxText = 200;

    /// <summary>Höchstzahl Einzelheiten je Regel, wie im Bericht.</summary>
    internal const int MaxNotes = 5;

    public static void Write(CommandContext ctx, Run run, ICatalogue catalogue)
    {
        string Title(RuleResult r) => Short(catalogue.Find(r.RuleId)?.Title.Get(ctx.Language) ?? r.RuleId);

        var open = run.Results.Where(r => r.Status == ResultStatus.Fail).OrderByDescending(r => r.Severity).ThenBy(r => r.RuleId, StringComparer.Ordinal).ToList();
        ctx.Line(CliStrings.Cli_DetailsOpen, CommandContext.N(open.Count));
        foreach (var r in open)
        {
            ctx.Line(CliStrings.Cli_DetailsFinding, CommandContext.SeverityName(r.Severity), r.RuleId, Title(r));
            ctx.Line(CliStrings.Cli_DetailsValues, Short(CommandContext.Value(r.Expected)), Short(CommandContext.Value(r.Actual)));
            Notes(ctx, r);
        }

        var notCheckable = run.Results.Where(r => r.Status == ResultStatus.NotCheckable).OrderBy(r => r.RuleId, StringComparer.Ordinal).ToList();
        ctx.Line(CliStrings.Cli_DetailsNotCheckable, CommandContext.N(notCheckable.Count));
        foreach (var r in notCheckable)
        {
            ctx.Line(CliStrings.Cli_DetailsRule, r.RuleId, Title(r));
            ctx.Line(CliStrings.Cli_DetailsReason, CommandContext.ReasonCode(r.ReasonCode));
            Notes(ctx, r);
        }
    }

    /// <summary>
    /// Kennzeichen mit den Einträgen der Register dazu, dann die Einzelheiten der Auswertung: Bei manchen Regeln sagt erst
    /// sie, was offen ist (LOGON-10: Soll 1, Ist 1, „Kennwort in Registry“). „Erfassung veraltet“ steht schon beim Lauf.
    /// </summary>
    private static void Notes(CommandContext ctx, RuleResult r)
    {
        var flags = CommandContext.FlagNames(r.Flags & ~ResultFlags.StaleSnapshot);
        var marks = new[] { flags, r.ExceptionId, r.TailoringId, r.MeasureId }.Where(m => !string.IsNullOrEmpty(m)).ToList();
        if (marks.Count > 0) ctx.Line(CliStrings.Cli_DetailsNote, string.Join(" · ", marks));
        var details = r.Details ?? [];
        foreach (var text in details.Take(MaxNotes)) ctx.Line(CliStrings.Cli_DetailsNote, Short(text));
        if (details.Count > MaxNotes) ctx.Line(CliStrings.Cli_DetailsNote, CommandContext.F(CliStrings.Cli_AndMore, details.Count - MaxNotes));
    }

    /// <summary>Höchstens <see cref="MaxText"/> Zeichen, ohne ein Zeichen aus zwei Hälften zu trennen.</summary>
    internal static string Short(string text)
    {
        if (text.Length <= MaxText) return text;
        int length = char.IsHighSurrogate(text[MaxText - 2]) ? MaxText - 2 : MaxText - 1;
        return string.Concat(text.AsSpan(0, length), "…");
    }
}
