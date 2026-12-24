// SPDX-License-Identifier: MIT
using Riegel.Commands.Output;
using Riegel.Commands.Parsing;
using Riegel.Commands.Resources;
using Riegel.Core.Baselines;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Services;

namespace Riegel.Commands.Commands;

/// <summary>
/// <c>baseline import &lt;path&gt; --plant &lt;dir&gt; --name &lt;name&gt;</c>, <c>baseline list --plant &lt;dir&gt;</c>,
/// <c>baseline remove &lt;id&gt; --plant &lt;dir&gt;</c> (spec 2.15, 7.7). Den Import (GPO-Sicherung, JSON, CSV) macht der
/// Baseline-Dienst, die Ablage unter <c>baselines/&lt;id&gt;.json</c> <see cref="PlantBaselines"/>. Entfernen liest die
/// Baseline nicht: Es muss auch gehen, wenn mit ihr sonst kein Befehl mehr läuft.
/// </summary>
internal static class BaselineCommands
{
    private static readonly OptionSpec Plant = new("--plant", OptionKind.Value);

    public static int Run(CommandContext ctx, IReadOnlyList<string> args) =>
        RegisterCommands.Dispatch(ctx, "baseline", args, new Dictionary<string, Func<CommandContext, IReadOnlyList<string>, int>>
        {
            ["import"] = Import,
            ["list"] = List,
            ["remove"] = Remove,
        });

    private static int Import(CommandContext ctx, IReadOnlyList<string> args)
    {
        var a = ArgumentParser.Parse("baseline import", args, [Plant, new("--name", OptionKind.Value)], maxPositional: 1);
        if (a.Positional.Count == 0) throw RglCodesCli.Error(RglCodesCli.MissingOption, "baseline import", "<path>");
        var source = Path.GetFullPath(a.Positional[0]);
        if (!File.Exists(source) && !Directory.Exists(source)) throw RiegelException.Common(RglCodesCommon.NotFound, source);
        var name = ApproveCommand.NotBlank(a, "--name", "<name>");
        var plant = ctx.OpenPlant(a.Required("--plant", "<folder>"), forWrite: true, "baseline import");
        var imported = ctx.Services.Baselines.Import(source, name, ReadLimits.Default);
        var path = PlantBaselines.Save(plant, imported, "en", ctx.Services.Catalogue, ctx.Services.Baselines);
        ctx.Line(Plural.Text("Cli_BaselineImported", imported.Rules.Count, imported.Baseline.Id, name, CommandContext.N(imported.Rules.Count), imported.Baseline.SourceSha256));
        ctx.Written(path);
        ctx.Note(CliStrings.Cli_BaselineLicenceNote);
        return CommandApp.Ok;
    }

    private static int List(CommandContext ctx, IReadOnlyList<string> args)
    {
        var a = ArgumentParser.Parse("baseline list", args, [Plant, new("--format", OptionKind.Value)]);
        var format = a.Choice("--format", "text", "json") ?? "text";
        var plant = ctx.OpenPlant(a.Required("--plant", "<folder>"), forWrite: false, "baseline list");
        var files = PlantBaselines.List(plant);
        if (format == "json")
        {
            JsonOutput.Write(ctx.Out, w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "riegel.cli.baselines/1");
                w.WriteStartArray("baselines");
                foreach (var file in files)
                {
                    w.WriteStartObject();
                    w.WriteString("id", file.Id);
                    w.WriteString("name", file.Name);
                    w.WriteNumber("rules", file.Rules.Count);
                    JsonOutput.StringOrNull(w, "sourceFileName", file.SourceFileName);
                    JsonOutput.StringOrNull(w, "sourceSha256", file.SourceSha256);
                    if (file.ImportedAtUtc is { } at) w.WriteString("importedAtUtc", UtcDateTimeOffsetConverter.Format(at));
                    else w.WriteNull("importedAtUtc");
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
            return CommandApp.Ok;
        }
        if (files.Count == 0) ctx.Line(CliStrings.Cli_BaselineNone);
        foreach (var file in files)
            ctx.Line(Plural.Text("Cli_BaselineLine", file.Rules.Count, file.Id, file.Name, CommandContext.N(file.Rules.Count),
                file.ImportedAtUtc is { } at ? CommandContext.T(at) : "–", file.SourceSha256 ?? "–"));
        return CommandApp.Ok;
    }

    private static int Remove(CommandContext ctx, IReadOnlyList<string> args)
    {
        var a = ArgumentParser.Parse("baseline remove", args, [Plant], maxPositional: 1);
        if (a.Positional.Count == 0) throw RglCodesCli.Error(RglCodesCli.MissingOption, "baseline remove", "<id>");
        var id = a.Positional[0];
        var plant = ctx.OpenPlant(a.Required("--plant", "<folder>"), forWrite: true, "baseline remove");
        if (!PlantBaselines.Remove(plant, id)) throw RglCodesCli.Error(RglCodesCli.BaselineNotFound, id);
        ctx.Line(CliStrings.Cli_BaselineRemoved, id);
        return CommandApp.Ok;
    }
}
