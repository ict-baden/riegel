// SPDX-License-Identifier: MIT
using Riegel.Core.Baselines;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Model.Reports;
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.Tests.TestSupport;
using Riegel.ViewModels;

namespace Riegel.Tests.Windows.App;

/// <summary>Baselines in der Oberfläche: dieselbe Ablage und dieselbe Prüfung wie in der Befehlszeile.</summary>
[Collection(AppCollection.Name)]
public sealed class BaselineAppTests
{
    private static BaselineRule Rule(RegValueType type, System.Text.Json.JsonElement expected) => new("K1", "Vorgabe", null, null,
        new RegistryCheck(@"HKLM\SOFTWARE\Policies\Kunde", "W", type, null, CheckOperator.Eq, expected, WhenMissing.Fail, null, null, null), null, null);

    private static AppSession Session() => new(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);

    [Fact]
    public void Nicht_auswertbare_Baseline_wird_nicht_gespeichert() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        string Source(string name, BaselineRule rule)
        {
            var path = Path.Combine(temp.Path, name);
            RiegelJson.WriteFile(path, new BaselineFile(SchemaIds.Baseline, "kunde", "Kunde", null, null, null, null, [rule]));
            return path;
        }
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        var e = await Assert.ThrowsAsync<RiegelException>(() => session.ImportBaselineAsync(Source("schlecht.json", Rule(RegValueType.Binary, JsonValues.Text("AQIDBAUG"))), "Kunde"));
        Assert.Equal(RglCodesEngine.OperatorMismatch, e.Code);
        Assert.False(Directory.Exists(plant.PathOf("baselines")));
        await session.ImportBaselineAsync(Source("gut.json", Rule(RegValueType.Dword, JsonValues.Number(1))), "Kunde");
        Assert.Equal("K1", session.Plant!.Baselines.Single().Rules.Single().Id);
        Assert.Equal("Kunde", PlantBaselines.List(plant.Plant).Single().Name);
    });

    /// <summary>Anlage, die Riegel 1.0.0 mit einer unbrauchbaren Baseline hinterlassen hat: öffnen und entfernen geht.</summary>
    [Fact]
    public void Beschaedigte_Anlage_oeffnet_sich_und_die_Baseline_laesst_sich_entfernen() => Sta.Run(async () =>
    {
        using var plant = new TempPlant();
        Directory.CreateDirectory(plant.PathOf("baselines"));
        RiegelJson.WriteFile(plant.PathOf("baselines/alt.json"), new BaselineFile(SchemaIds.Baseline, "alt", "Alt", null, null, null, null,
            [Rule(RegValueType.Binary, JsonValues.Text("AQIDBAUG"))]));
        // … und eine, die sich nicht einmal lesen lässt
        File.WriteAllText(plant.PathOf("baselines/kaputt.json"), "{ kein JSON");
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        var vm = new MainViewModel(session, new TestDialogs());
        try
        {
            Assert.Equal(["alt", "kaputt"], session.Plant!.Baselines.Select(b => b.Id));
            // Der Hinweis bleibt über allen Seiten stehen, bis die letzte unbrauchbare Baseline entfernt ist
            Assert.True(vm.HasBaselineProblem);
            Assert.Contains("kaputt", vm.BaselineProblem, StringComparison.Ordinal);
            await session.RemoveBaselineAsync("kaputt");
            Assert.StartsWith(RglCodesEngine.OperatorMismatch, vm.BaselineProblem, StringComparison.Ordinal);
            Assert.Contains("baseline remove alt", vm.BaselineProblem, StringComparison.Ordinal);
            // Mit dem eingebetteten Regelwerk geht es weiter: Regeln sind da, das Register wird geprüft
            Assert.NotNull(session.Plant!.Rule("NET-08"));
            vm.ShowBaselinesCommand.Execute(null);
            Assert.Same(vm.Catalogue, vm.SelectedPage);
            await session.RemoveBaselineAsync("alt");
            Assert.False(vm.HasBaselineProblem);
            Assert.Empty(session.Plant!.Baselines);
            Assert.Empty(Directory.GetFiles(plant.PathOf("baselines")));
        }
        finally { vm.Detach(); }
    });

    private const string Header = "id,title,severity,type,key,value,op,expected,valueType\n";

    private static string Csv(string folder, string id, string name = "kunde.csv")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, Header + $"{id},Vorgabe {id},high,registry,HKLM\\SOFTWARE\\Policies\\Kunde,{id},eq,1,dword\n");
        return path;
    }

    /// <summary>
    /// Die Oberfläche prüfte die Register nur gegen das eigene Regelwerk: Eine Ausnahme zu einer Regel der Baseline galt als
    /// ungültig (RGL-0422), die Freigabe endete mit RGL-0448, und der Dialog kannte weder Regel noch Schwere.
    /// </summary>
    [Fact]
    public void Ausnahme_zu_einer_Regel_der_Baseline_laesst_sich_freigeben() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var export = SnapshotBuilder.Windows10Ltsc2019("HMI-TEST").CollectedAt(DateTimeOffset.UtcNow.AddDays(-1)).WriteTo(temp.Sub("export"));
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        await session.ImportBaselineAsync(Csv(temp.Sub("b"), "K1"), "kunde");
        await session.ImportAsync([export], null, null, writeRecord: false);

        var result = session.Plant!.Machine("HMI-TEST")!.Latest!.Results.Single(r => r.RuleId == "IMP-kunde-K1");
        Assert.Equal(ResultStatus.Fail, result.Status);
        var dialog = ExceptionDialogViewModel.ForResult(session.Plant, "HMI-TEST", result, session.Plant.Rule(result.RuleId), "Vorgabe K1");
        Assert.Equal(Texts.Severity(Severity.High), dialog.Severity);
        Assert.Empty(dialog.Warnings);
        dialog.Justification = "Der Wert wird vom Hersteller nicht unterstützt, siehe Dokument.";
        dialog.Category = dialog.Categories.First(c => c.Value == ReasonCategory.TechnicalNecessity);
        Assert.True(dialog.Accept());
        await session.SaveExceptionAsync(dialog.Result!);

        var today = session.Plant.Today;
        await session.ApproveEntriesAsync(RegisterKind.Exceptions, ["EX-0001"], new Approval("QS", null, today, today.AddMonths(6), "CHG-1", null));
        Assert.Empty(session.Plant.Issues);
        Assert.Equal(RegisterEntryState.Valid, session.Plant.Info(session.Plant.Registers.Exceptions.Exceptions.Single()).State);
        // Das Regelwerk zeigt weiter die mitgelieferten Regeln, die Baseline steht darunter
        var catalogue = new CatalogueViewModel(session, new TestDialogs());
        catalogue.OnPlantChanged();
        Assert.DoesNotContain(catalogue.Rows, r => r.Id.StartsWith("IMP-", StringComparison.Ordinal));
        Assert.Equal("kunde", catalogue.Baselines.Single().Id);
    });

    /// <summary>Ein zweiter Import mit demselben Namen ersetzte die vorhandene Baseline ohne Rückfrage; ihre Regeln waren weg.</summary>
    [Fact]
    public void Gleicher_Name_mit_anderem_Inhalt_ersetzt_nichts_ohne_Bestaetigung() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        string first = Csv(temp.Sub("a"), "K1"), second = Csv(temp.Sub("b"), "K9");
        using var session = Session();
        var notices = new List<NoticeKind>();
        session.Notice += (kind, _) => notices.Add(kind);
        await session.OpenAsync(plant.Folder, readOnly: false);
        string[] Rules() => [.. session.Plant!.Baselines.Select(b => b.Id + ":" + string.Join(",", b.Rules.Select(r => r.Id)))];
        await session.ImportBaselineAsync(first, "kunde");

        // Dieselbe Quelle noch einmal: nichts zu tun, keine Rückfrage
        await session.ImportBaselineAsync(first, "kunde", _ => throw new InvalidOperationException("keine Rückfrage"));
        Assert.Equal(NoticeKind.Info, notices[^1]);

        // Ohne Entscheidung oder abgebrochen: K1 bleibt
        var e = await Assert.ThrowsAsync<RiegelException>(() => session.ImportBaselineAsync(second, "kunde"));
        Assert.Equal(RglCodesCommon.AlreadyExists, e.Code);
        await session.ImportBaselineAsync(second, "kunde", _ => null);
        Assert.Equal(["kunde:K1"], Rules());

        // Anderer Name: beide sind da, und beide werden ausgewertet
        BaselineChoice? Choose(BaselineConflict conflict, Action<BaselineDialogViewModel> fill)
        {
            var dialog = new BaselineDialogViewModel(conflict);
            fill(dialog);
            return dialog.Accept() ? dialog.Result : null;
        }
        await session.ImportBaselineAsync(second, "kunde", c => Choose(c, d =>
        {
            Assert.Equal("kunde 2", d.Name);
            Assert.True(d.CanAccept);
            d.Name = "Kunde";
            Assert.False(d.CanAccept);
            Assert.NotNull(d.Error);
            d.Name = "Kunde neu";
        }));
        Assert.Equal(["kunde-neu:K9", "kunde:K1"], Rules().Order(StringComparer.Ordinal));
        Assert.Null(session.Plant!.BaselineProblem);
        Assert.NotNull(session.Plant.Rule("IMP-kunde-neu-K9"));

        // Ausdrücklich ersetzen
        await session.ImportBaselineAsync(second, "kunde", c => Choose(c, d => d.Replace = true));
        Assert.Contains("kunde:K9", Rules());
    });

    /// <summary>Der Vorschlag ist immer frei – auch wenn der Name den Kurznamen (40 Zeichen) schon füllt oder keine lateinischen Zeichen hat.</summary>
    [Theory]
    [InlineData("kunde", "kunde 2", "kunde-2")]
    [InlineData("Vorgaben der Instandhaltung für alle Linien im Werk Süd", null, null)]
    [InlineData("基线", "基线 2", "2")]
    [InlineData("riegel", "riegel 2", "riegel-2")]
    public void Vorgeschlagener_Name_ist_frei(string name, string? suggested, string? id)
    {
        var file = new BaselineFile(SchemaIds.Baseline, PlantBaselines.IdOf(name), name, null, null, null, null, []);
        var imported = new ImportedBaseline(new BaselineRef(file.Id, name, BaselineSourceKind.Csv, "aa", "x.csv", DateTimeOffset.UtcNow, 0), []);
        var dialog = new BaselineDialogViewModel(new BaselineConflict(file, imported, [file.Id]));
        Assert.True(dialog.CanAccept, dialog.Name);
        Assert.NotEqual(file.Id, PlantBaselines.IdOf(dialog.Name));
        if (suggested is not null) Assert.Equal((suggested, id), (dialog.Name, PlantBaselines.IdOf(dialog.Name)));
    }

    /// <summary>Lässt sich eine Baseline nicht entfernen, sagt die Oberfläche das, statt „entfernt“ zu melden.</summary>
    [Fact]
    public void Nicht_entfernte_Baseline_ist_ein_Fehler() => Sta.Run(async () =>
    {
        using var plant = new TempPlant();
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        var e = await Assert.ThrowsAsync<RiegelException>(() => session.RemoveBaselineAsync("fehlt"));
        Assert.Equal("RGL-0464", e.Code);
    });

    /// <summary>Eine JSON-Quelle bringt ihre ID mit: Unter anderem Namen bekommt sie eine neue.</summary>
    [Fact]
    public void Zweite_Fassung_einer_JSON_Baseline_unter_anderem_Namen() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        string Source(int expected)
        {
            var path = Path.Combine(temp.Sub(expected.ToString(System.Globalization.CultureInfo.InvariantCulture)), "vorgaben.json");
            RiegelJson.WriteFile(path, new BaselineFile(SchemaIds.Baseline, "linie3", "Linie 3", null, null, null, null, [Rule(RegValueType.Dword, JsonValues.Number(expected))]));
            return path;
        }
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        await session.ImportBaselineAsync(Source(1), "vorgaben");
        await session.ImportBaselineAsync(Source(2), "vorgaben", _ => new BaselineChoice("Linie 3 Entwurf"));
        Assert.Equal(["linie-3-entwurf", "linie3"], PlantBaselines.List(plant.Plant).Select(b => b.Id));
        Assert.NotNull(session.Plant!.Rule("IMP-linie3-K1"));
        Assert.NotNull(session.Plant.Rule("IMP-linie-3-entwurf-K1"));
    });
}
