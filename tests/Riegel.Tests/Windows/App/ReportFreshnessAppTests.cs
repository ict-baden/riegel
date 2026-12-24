// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using Riegel.Core.Evidence;
using Riegel.Core.Model;
using Riegel.Core.Model.Reports;
using Riegel.Core.Registers;
using Riegel.Core.Services;
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.Tests.Cli;
using Riegel.Tests.TestSupport;
using Riegel.UI;
using Riegel.ViewModels;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Windows.App;

/// <summary>
/// Oberfläche nach Änderungen an Registern und Einstellungen: Hinweis über den Seiten, kein zweiter Eintrag zur selben
/// Regel, neue Auswertung vor Bericht und Nachweispaket. Der Ablauf mit der Tastatur steht in <see cref="WalkthroughTests"/>.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ReportFreshnessAppTests
{
    private const string Host = "HMI-TEST";

    private static void With(Func<AppSession, MainViewModel, TestDialogs, TempFolder, Task> test) => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        using var session = new AppSession(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);
        await session.OpenAsync(plant.Folder, readOnly: false);
        await session.ImportAsync([SnapshotBuilder.Windows10Ltsc2019(Host).CollectedAt(DateTimeOffset.UtcNow.AddDays(-2)).WriteTo(temp.Sub("export"))], null, null, writeRecord: false);
        var dialogs = new TestDialogs();
        var vm = new MainViewModel(session, dialogs);
        try { await test(session, vm, dialogs, temp); }
        finally { vm.Detach(); }
    });

    private static DocumentRequest Report(TempFolder temp, bool evidence = false) =>
        new(DocumentKind.PlantReport, Path.Combine(temp.Path, Guid.NewGuid().ToString("N")), "en", Formats: [ReportFormat.Csv], Evidence: evidence);

    private static VerifyStatus Verify(IReadOnlyList<string> files) =>
        RiegelServices.CreateDefault(new NullPlatform()).Evidence.Verify(files.Single(f => f.EndsWith(".zip", StringComparison.Ordinal)), ReadLimits.Default).Status;

    [Fact]
    public void Vorhandener_Eintrag_oeffnet_sich_statt_eines_Duplikats() => With(async (session, vm, dialogs, _) =>
    {
        vm.Results.SelectHost(Host);
        vm.Results.Selected = vm.Results.Rows.First(r => r.Status == ResultStatus.Fail && r.Result.Actual is not null);
        var rule = vm.Results.Selected.RuleId;
        // Einträge für Gruppe und Anlage: Es gilt der genaueste, wie in der Auswertung
        await session.SaveExceptionAsync(Exception("EX-0001", rule, All));
        await session.SaveExceptionAsync(Exception("EX-0002", rule, Groups("g-hmi")));
        await session.SaveTailoringAsync(Tailoring("TL-0001", rule, Groups("g-hmi")));
        await session.SaveMeasureAsync(Measure("M-0001", rule, Machines(Host), session.Plant!.Today.AddDays(30)));
        Assert.Equal(rule, vm.Results.Selected!.RuleId);
        Assert.True(vm.HasOutdated);
        Assert.Contains(vm.Results.DetailRegisters, l => l.Contains("EX-0002", StringComparison.Ordinal));

        var titles = new List<string>();
        dialogs.OnShow = d => { titles.Add(d.Title); return true; };
        await vm.Results.ExceptionCommand.ExecuteAsync();
        await vm.Results.TailorCommand.ExecuteAsync();
        await vm.Results.MeasureCommand.ExecuteAsync();
        Assert.Equal(["EX-0002", "TL-0001", "M-0001"], titles.Select(t => new[] { "EX-0002", "TL-0001", "M-0001" }.FirstOrDefault(id => t.Contains(id, StringComparison.Ordinal))));
        var registers = session.Plant!.Registers;
        Assert.Equal((2, 1, 1), (registers.Exceptions.Exceptions.Count, registers.Tailoring.Entries.Count, registers.Measures.Measures.Count));
    });

    [Fact]
    public void Hinweis_bleibt_bis_zur_neuen_Auswertung() => With(async (session, vm, _, _) =>
    {
        Assert.False(vm.HasOutdated);
        Assert.False(vm.ReEvaluateCommand.CanExecute(null));
        await session.SavePlantAsync(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } }, "ok");
        Assert.True(vm.HasOutdated);
        Assert.Equal(Host, vm.OutdatedHosts);
        await vm.ReEvaluateCommand.ExecuteAsync();
        Assert.False(vm.HasOutdated);
        Assert.Null(vm.OutdatedText);
    });

    /// <summary>Fehlt der Export, lässt sich der Rechner nicht neu auswerten; er wurde ohne Hinweis übergangen.</summary>
    [Fact]
    public void Rechner_ohne_Export_wird_genannt() => With(async (session, vm, _, _) =>
    {
        await session.SaveExceptionAsync(Exception("EX-0001", session.Plant!.Machine(Host)!.Latest!.Results.First(r => r.Status == ResultStatus.Fail).RuleId, All));
        var snapshots = Path.Combine(session.Plant.Folder, "snapshots");
        await Sta.ChangeFiles(() => Directory.Delete(snapshots, recursive: true));
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (kind, text) => notices.Add((kind, text));
        await vm.ReEvaluateCommand.ExecuteAsync();
        Assert.Equal(NoticeKind.Warning, notices[^1].Kind);
        Assert.Contains(Host + " (RGL-0002)", notices[^1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public void Nachweispaket_nach_geaenderter_Einstellung_laesst_sich_nachpruefen() => With(async (session, vm, _, temp) =>
    {
        await session.SavePlantAsync(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } }, "ok");
        // Eingaben auf der Berichtsseite überstehen die Auswertung davor
        vm.Reports.PerformedBy = "Werkstatt";
        vm.Reports.OutputFolder = temp.Path;
        vm.Reports.Host = vm.Reports.HostChoices.Single(c => c.Value == Host);
        (vm.Reports.Pdf, vm.Reports.Xlsx, vm.Reports.Csv, vm.Reports.Evidence) = (false, false, true, true);
        await vm.Reports.PlantReportCommand.ExecuteAsync();
        Assert.Equal(("Werkstatt", temp.Path, Host), (vm.Reports.PerformedBy, vm.Reports.OutputFolder, vm.Reports.Host.Value));
        Assert.Equal(VerifyStatus.Reproduced, Verify(Directory.GetFiles(temp.Path, "*.zip", SearchOption.AllDirectories)));
        Assert.False(vm.HasOutdated);
    });

    [Fact]
    public void Im_Pruefermodus_Hinweis_statt_neuer_Auswertung() => With(async (session, vm, _, temp) =>
    {
        var folder = session.Plant!.Folder;
        var rule = session.Plant.Machine(Host)!.Latest!.Results.First(r => r.Status == ResultStatus.Fail).RuleId;
        await session.SaveExceptionAsync(Exception("EX-0001", rule, All));
        await session.OpenAsync(folder, readOnly: true);
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (kind, text) => notices.Add((kind, text));
        Assert.True(vm.HasOutdated);
        Assert.False(vm.CanReEvaluate);
        Assert.EndsWith(Loc.T("Main_OutdatedReadOnly"), vm.OutdatedText, StringComparison.Ordinal);

        // Nur Register geändert: Bericht und Paket entstehen, der Hinweis nennt den Rechner
        var files = await session.GenerateAsync(Report(temp, evidence: true));
        Assert.Equal(NoticeKind.Warning, notices[^1].Kind);
        Assert.Contains(Host, notices[^1].Text, StringComparison.Ordinal);
        Assert.Equal(VerifyStatus.Reproduced, Verify(files));

        // Einstellung geändert: kein Paket, das verify nicht bestätigen könnte
        await session.OpenAsync(folder, readOnly: false);
        await session.SavePlantAsync(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } }, "ok");
        await session.OpenAsync(folder, readOnly: true);
        var request = Report(temp, evidence: true);
        var e = await Assert.ThrowsAsync<RiegelException>(() => session.GenerateAsync(request));
        Assert.Equal(RglCodesDataOutputs.RunOutdated, e.Code);
        Assert.False(Directory.Exists(request.OutDir));
    });

    /// <summary>Die Übersicht nimmt auch andere Anlagen auf, für die kein Balken über den Seiten steht: Der Hinweis nennt sie alle.</summary>
    [Fact]
    public void Uebersicht_nennt_veraltete_Rechner_jeder_Anlage() => With(async (session, _, _, temp) =>
    {
        using var other = new TempPlant(TempPlant.Default() with { Name = "Linie 4" });
        Riegel.Tests.Cli.Cli.Run("import", SnapshotBuilder.Windows10Ltsc2019(Host).CollectedAt(TestRuns.Collected).WriteTo(temp.Sub("andere")), "--plant", other.Folder);
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (kind, text) => notices.Add((kind, text));
        Task Summary() => session.GenerateAsync(new DocumentRequest(DocumentKind.Summary, Path.Combine(temp.Path, Guid.NewGuid().ToString("N")), "en", PlantFolders: [other.Folder]));
        await Summary();
        Assert.Equal([NoticeKind.Success], notices.Select(n => n.Kind));

        var file = other.PathOf(TempPlant.PlantFile);
        var node = JsonNode.Parse(File.ReadAllText(file))!;
        node["settings"]!["updateMaxDays"] = 3650;
        File.WriteAllText(file, node.ToJsonString());
        await Summary();
        Assert.Equal((NoticeKind.Warning, Loc.F("Notice_ReportOutdated", $"Linie 4 ({Host})")), notices[^1]);

        await session.SavePlantAsync(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } }, "ok");
        await Summary();
        Assert.Equal((NoticeKind.Warning, Loc.F("Notice_ReportOutdated", $"Testanlage ({Host}), Linie 4 ({Host})")), notices[^1]);
    });

    /// <summary>
    /// Export mit Geheimnissen, ungeschwärzt abgelegt von Riegel 1.0.0: Vor dem Nachweispaket wertet Riegel neu aus und packt die
    /// geschwärzte Fassung; im Prüfermodus bleibt nur die Warnung.
    /// </summary>
    [Fact]
    public void Nachweispaket_mit_ungeschwaerzt_abgelegtem_Export() => With(async (session, vm, _, temp) =>
    {
        var folder = session.Plant!.Folder;
        var export = StoredSecretsTests.WithSecrets(DateTimeOffset.UtcNow.AddDays(-1)).WriteTo(temp.Sub("geheim"));
        await session.ImportAsync([export], null, null, writeRecord: false);
        await Sta.ChangeFiles(() => OldStorage.Restore(folder, export));
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (kind, text) => notices.Add((kind, text));

        await session.OpenAsync(folder, readOnly: true);
        Assert.True(HoldsSecret(await session.GenerateAsync(Report(temp, evidence: true))));
        Assert.Equal((NoticeKind.Warning, Loc.F("Notice_ExportUnredacted", Host)), notices[^1]);

        await session.OpenAsync(folder, readOnly: false);
        notices.Clear();
        var files = await session.GenerateAsync(Report(temp, evidence: true));
        Assert.DoesNotContain(notices, n => n.Kind == NoticeKind.Warning);
        Assert.False(HoldsSecret(files));
        Assert.Equal(VerifyStatus.Reproduced, Verify(files));
        // Herkunft und Sammler stehen im Importnachweis der ungeschwärzten Datei
        vm.Machines.Selected = vm.Machines.Rows.Single(r => r.Host == Host);
        Assert.Contains(vm.Machines.Collection, x => x.Key == Loc.T("Machines_Origin"));

        static bool HoldsSecret(IReadOnlyList<string> files)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(files.Single(f => f.EndsWith(".zip", StringComparison.Ordinal)));
            return zip.Entries.Where(e => e.FullName.EndsWith(".snapshot.json", StringComparison.Ordinal))
                .Any(e => new StreamReader(e.Open()).ReadToEnd().Contains("geheim-inf", StringComparison.Ordinal));
        }
    });
}
