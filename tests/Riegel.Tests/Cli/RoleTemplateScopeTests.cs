// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Registers;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Cli;

/// <summary>
/// Eine eingebaute Rollenvorlage gilt für die Gruppen ihrer Rolle. Vorher nahm die Vorlage für Bedienstationen die Regeln
/// für die ganze Anlage aus dem Prüfumfang, auch für Server – mit der Begründung „Bedienbild am Leitstand“.
/// </summary>
public sealed class RoleTemplateScopeTests
{
    private static readonly string[] HmiRules = ["DEF-03", "LIFE-03", "LOGON-09"];

    private static TempPlant Plant(params MachineGroup[] groups) => new(TempPlant.Default() with
    {
        Groups = groups,
        Machines =
        [
            new PlantMachine("HMI-TEST", groups.FirstOrDefault(g => g.Role == MachineRole.Hmi)?.Id, null, false, null, null),
            new PlantMachine("HIST-TEST", groups.FirstOrDefault(g => g.Role == MachineRole.Historian)?.Id, null, false, null, null),
        ],
    });

    private static readonly MachineGroup Hmi = new("g-hmi", "Bedienstationen", MachineRole.Hmi), Hmi2 = new("g-panel", "Panels", MachineRole.Hmi),
        Historian = new("g-hist", "Historian", MachineRole.Historian);

    private static IReadOnlyList<TailoringEntry> Entries(TempPlant plant) =>
        RiegelJson.ReadFile<TailoringFile>(plant.PathOf("tailoring.json"), 1 << 20).Entries;

    [Fact]
    public void Vorlage_fuer_Bedienstationen_laesst_den_Historian_im_Pruefumfang()
    {
        using var culture = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = Plant(Hmi, Hmi2, Historian);
        foreach (var host in new[] { "HMI-TEST", "HIST-TEST" })
            Cli.Run("import", SnapshotBuilder.Windows10Ltsc2019(host).WriteTo(temp.Sub(host)), "--plant", plant.Folder);

        var import = Cli.Run("tailoring", "import-template", "hmi", "--plant", plant.Folder);
        Assert.True(import.Exit == 0, import.ToString());
        Assert.Contains("Scope: groups g-hmi, g-panel", import.Out, StringComparison.Ordinal);
        Assert.Equal("", import.Err);
        Assert.Equal(HmiRules, Entries(plant).Select(t => t.RuleId).Order(StringComparer.Ordinal));
        Assert.All(Entries(plant), t => Assert.True(!t.Scope.AllMachines && t.Scope.Groups.SequenceEqual(["g-hmi", "g-panel"])));

        var approve = Cli.Run(["tailoring", "approve", "--plant", plant.Folder, "--role", "QS", "--record", "CHG-1", "--review-by", "2027-06-01", "--ids",
            .. Entries(plant).Select(t => t.Id)]);
        Assert.True(approve.Exit == 0, approve.ToString());
        var runs = Cli.Run("import", plant.PathOf("snapshots"), "--plant", plant.Folder, "--reevaluate", "--format", "json").Json().GetProperty("machines")
            .EnumerateArray().Select(m => RiegelJson.Deserialize<Run>(System.Text.Encoding.UTF8.GetBytes(m.GetProperty("run").GetRawText()))).ToDictionary(r => r.HostName);
        foreach (var rule in HmiRules)
        {
            Assert.Equal(ResultStatus.OutOfScope, runs["HMI-TEST"].Results.Single(r => r.RuleId == rule).Status);
            Assert.NotEqual(ResultStatus.OutOfScope, runs["HIST-TEST"].Results.Single(r => r.RuleId == rule).Status);
        }
    }

    [Fact]
    public void Ohne_passende_Gruppe_gilt_sie_wie_bisher_fuer_alle_mit_Hinweis()
    {
        using var culture = new UiCulture("en");
        using var plant = Plant(Historian);
        var import = Cli.Run("tailoring", "import-template", "hmi", "--plant", plant.Folder);
        Assert.Equal(0, import.Exit);
        Assert.Contains("apply to all machines", import.Err, StringComparison.Ordinal);
        Assert.Contains("g-hist", import.Err, StringComparison.Ordinal);
        Assert.All(Entries(plant), t => Assert.True(t.Scope.AllMachines));
    }

    [Fact]
    public void Gruppen_ausdruecklich_waehlen()
    {
        using var culture = new UiCulture("en");
        using var plant = Plant(Hmi, Historian);
        var unknown = Cli.Run("tailoring", "import-template", "hmi", "--plant", plant.Folder, "--group", "g-fehlt");
        Assert.Equal(3, unknown.Exit);
        Assert.Contains("RGL-0452", unknown.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(plant.PathOf("tailoring.json")));

        Assert.Equal(0, Cli.Run("tailoring", "import-template", "hmi", "--plant", plant.Folder, "--group", "G-HIST").Exit);
        Assert.All(Entries(plant), t => Assert.Equal(["g-hist"], t.Scope.Groups));

        // Vorhandene Einträge behalten ihren Bereich
        Assert.Equal(0, Cli.Run("tailoring", "import-template", "hmi", "--plant", plant.Folder).Exit);
        Assert.Equal(["g-hist", "g-hist", "g-hist", "g-hmi", "g-hmi", "g-hmi"], Entries(plant).OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => t.Scope.Groups.Single()));
    }

    /// <summary>Eine Vorlagendatei des Anlagenbauers bleibt, wie sie ist – außer mit <c>--group</c>.</summary>
    [Fact]
    public void Eigene_Vorlagendatei_behaelt_ihren_Bereich()
    {
        using var plant = Plant(Hmi, Historian);
        var file = Path.Combine(RepoPaths.Templates, "tailoring", "hmi.tailoring-template.json");
        Assert.Equal(0, Cli.Run("tailoring", "import-template", file, "--plant", plant.Folder).Exit);
        Assert.All(Entries(plant), t => Assert.True(t.Scope.AllMachines));
        Assert.Equal(0, Cli.Run("tailoring", "import-template", file, "--plant", plant.Folder, "--group", "g-hmi").Exit);
        Assert.Equal(3, Entries(plant).Count(t => t.Scope.Groups.SequenceEqual(["g-hmi"])));
        // nur für den Zuschnitt
        Assert.Equal(3, Cli.Run("exceptions", "import-template", "beispiel-anlagenbau", "--plant", plant.Folder, "--group", "g-hmi").Exit);
    }

    [Fact]
    public void Jede_eingebaute_Vorlage_hat_eine_Rolle()
    {
        var names = Directory.EnumerateFiles(Path.Combine(RepoPaths.Templates, "tailoring")).Select(f => Path.GetFileName(f).Split('.')[0]);
        Assert.Equal(names.Order(StringComparer.Ordinal), RoleTemplates.Roles.Keys.Order(StringComparer.Ordinal));
    }
}
