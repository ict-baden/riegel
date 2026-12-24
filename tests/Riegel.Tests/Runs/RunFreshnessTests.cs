// SPDX-License-Identifier: MIT
using Riegel.Core.Baselines;
using Riegel.Core.Model;
using Riegel.Core.Registers;
using Riegel.Core.Services;
using Riegel.Tests.Cli;
using Riegel.Tests.Plants;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Runs;

/// <summary>
/// Veraltete Läufe erkennen: Register, Einstellungen, Baselines oder Regelwerk nach der Auswertung geändert. Mit der echten
/// Engine, weil „nicht veraltet“ heißt, dass eine erneute Auswertung dasselbe ergibt.
/// </summary>
public sealed class RunFreshnessTests
{
    private const string Host = "HMI-TEST";

    /// <summary>Anlage mit einem importierten Rechner; Register gehen über den Dienst, damit es Verlaufskopien gibt.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly TempPlant _plant = new();

        public Rig(string language = "en")
        {
            Clock = new FixedClock();
            Services = RiegelServices.Create(new NullPlatform(), Clock);
            using var _ = new UiCulture(language);
            Services.Plants.Import(Plant, [SnapshotBuilder.Windows10Ltsc2019(Host).CollectedAt(new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero)).WriteTo(Path.Combine(_plant.Folder, "eingang"))],
                new ImportOptions(null, null, null));
        }

        public FixedClock Clock { get; }
        public RiegelServices Services { get; }
        public Plant Plant => Services.Plants.Open(_plant.Folder, readOnly: false);
        public Run Latest => Services.Plants.LoadRun(Plant, Services.Plants.ListRuns(Plant, Host)[^1].Id);

        /// <summary>Erster offene Befund, für den eine Ausnahme mit seinem Istwert gilt.</summary>
        public RuleResult Finding => Latest.Results.First(r => r.Status == ResultStatus.Fail && r.Actual is not null);

        public void Registers(Func<RegisterSet, RegisterSet> change)
        {
            var current = Services.Registers.Load(Plant);
            Services.Registers.Save(Plant, change(current), current.Hashes);
        }

        public void Settings(Func<Plant, Plant> change)
        {
            var plant = Plant;
            Services.Plants.SavePlant(change(plant), plant.FileSha256!);
        }

        public (bool Registers, bool Evaluation, bool Reproducible) Check()
        {
            var run = Latest;
            var f = Assert.Single(Services.Freshness.Check(Plant, [run]));
            Assert.Equal((Host, run.Id), (f.HostName, f.RunId));
            return (f.RegistersChanged, f.EvaluationChanged, Services.Freshness.NotReproducible(Plant, [run]).Count == 0);
        }

        public void Evaluate(string language = "en") =>
            Services.Runs.EvaluateAndStore(Plant, Services.Plants.RunSnapshotPath(Plant, Latest), new RunOptions(ImportedAtUtc: Latest.ImportedAtUtc, Language: language));

        public void Dispose() => _plant.Dispose();
    }

    private static readonly (bool, bool, bool) Fresh = (false, false, true);

    private static RegisterSet With(RegisterSet r, ExceptionEntry e) => r with { Exceptions = r.Exceptions with { Exceptions = [e] } };

    [Fact]
    public void Freigegebene_Ausnahme_macht_den_Lauf_veraltet_bis_er_neu_ausgewertet_ist()
    {
        using var rig = new Rig();
        Assert.Equal(Fresh, rig.Check());
        var finding = rig.Finding;
        var entry = Exception("EX-0001", finding.RuleId, Machines(Host), accepted: finding.Actual);

        // beantragt: das Ergebnis bekäme das Kennzeichen „Ausnahme beantragt“
        rig.Registers(r => With(r, entry));
        Assert.Equal((true, false, true), rig.Check());
        rig.Evaluate();
        Assert.Equal(Fresh, rig.Check());

        // freigegeben: bewusst offen – das Paket bliebe nachprüfbar, denn es enthält die Fassung des Laufs
        rig.Registers(r => With(r, entry.Approve()));
        Assert.Equal((true, false, true), rig.Check());
        rig.Evaluate();
        Assert.Equal(Fresh, rig.Check());
        Assert.Equal(ResultStatus.Exception, rig.Latest.Results.Single(r => r.RuleId == finding.RuleId).Status);
    }

    /// <summary>
    /// Beantragt und ausgewertet am einen Tag, freigegeben am nächsten: Am Auswertungstag des Laufs läge die Freigabe in der
    /// Zukunft, sie zählt trotzdem. Vergeht danach nur Zeit, wird der Lauf nicht von selbst veraltet.
    /// </summary>
    [Fact]
    public void Freigabe_an_einem_spaeteren_Tag_zaehlt_Ablauf_allein_nicht()
    {
        using var rig = new Rig();
        var finding = rig.Finding;
        var entry = Exception("EX-0001", finding.RuleId, Machines(Host), accepted: finding.Actual);
        rig.Registers(r => With(r, entry));
        rig.Evaluate();
        rig.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(Fresh, rig.Check());
        rig.Registers(r => With(r, entry.Approve(Today.AddDays(1), Today.AddDays(60))));
        Assert.Equal((true, false, true), rig.Check());
        var shown = rig.Services.Freshness.WithRegisters(rig.Plant, rig.Latest, rig.Services.Registers.Load(rig.Plant)).Single(r => r.RuleId == finding.RuleId);
        Assert.Equal((ResultStatus.Exception, ResultFlags.None), (shown.Status, shown.Flags & RegisterLookup.Flags));
        rig.Evaluate();
        Assert.Equal(Fresh, rig.Check());

        rig.Clock.Advance(TimeSpan.FromDays(90));
        Assert.Equal(Fresh, rig.Check());
    }

    [Fact]
    public void Eintrag_fuer_einen_anderen_Rechner_aendert_nichts()
    {
        using var rig = new Rig();
        rig.Registers(r => With(r, Exception("EX-0001", rig.Finding.RuleId, Machines("W11-TEST"), accepted: "*").Approve()));
        Assert.Equal(Fresh, rig.Check());
    }

    /// <summary>Der Fall, in dem verify ein echtes Paket „abweichend“ nannte: LIFE-02 mit anderer Frist.</summary>
    [Fact]
    public void Geaenderte_Frist_zaehlt_nur_wenn_sie_Ergebnisse_aendert()
    {
        using var rig = new Rig();
        rig.Settings(p => p with { Settings = p.Settings with { StaleDays = 3650 } });
        Assert.Equal(Fresh, rig.Check());
        rig.Settings(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } });
        Assert.Equal((false, true, false), rig.Check());
        rig.Evaluate();
        Assert.Equal(Fresh, rig.Check());
        rig.Settings(p => p with { Settings = p.Settings with { StaleDays = 1 } });
        Assert.Equal((false, true, false), rig.Check());
    }

    /// <summary>Der Rechner wechselt die Gruppe: Ein Zuschnitt dieser Gruppe gilt nicht mehr, auch mit demselben Register.</summary>
    [Fact]
    public void Andere_Gruppe_zaehlt_wie_ein_geaendertes_Register()
    {
        using var rig = new Rig();
        var rule = rig.Finding.RuleId;
        rig.Registers(r => r with { Tailoring = r.Tailoring with { Entries = [Tailoring("TL-0001", rule, Groups("g-hmi")).Approve()] } });
        rig.Evaluate();
        Assert.Equal(ResultStatus.OutOfScope, rig.Latest.Results.Single(r => r.RuleId == rule).Status);
        Assert.Equal(Fresh, rig.Check());
        rig.Settings(p => p with { Machines = [.. p.Machines.Select(m => m with { GroupId = null })] });
        Assert.Equal((true, false, false), rig.Check());
    }

    [Fact]
    public void Neue_Baseline_ist_ein_anderes_Regelwerk()
    {
        using var rig = new Rig();
        using var temp = new TempFolder();
        var csv = Path.Combine(temp.Path, "kunde.csv");
        File.WriteAllText(csv, "id,title,severity,type,key,value,op,expected,valueType\nK1,Vorgabe,high,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,eq,1,dword\n");
        PlantBaselines.Save(rig.Plant, rig.Services.Baselines.Import(csv, "kunde", ReadLimits.Default), "en", rig.Services.Catalogue, rig.Services.Baselines);
        Assert.Equal((false, true, false), rig.Check());
        rig.Evaluate();
        Assert.Equal(Fresh, rig.Check());
    }

    /// <summary>Detailtexte stehen in der Sprache der Auswertung; die Sprache allein macht keinen Lauf veraltet.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("zh-Hans")]
    public void Andere_Sprache_ist_keine_Aenderung(string language)
    {
        using var rig = new Rig(language);
        Assert.Contains(rig.Latest.Results, r => r.Details is { Count: > 0 });
        Assert.Equal(Fresh, rig.Check());
    }

    /// <summary>Ist das Register in der Fassung des Laufs nirgends mehr da, kann verify den Lauf nicht nachprüfen.</summary>
    [Fact]
    public void Fehlende_Fassung_des_Registers()
    {
        using var rig = new Rig();
        rig.Registers(r => With(r, Exception("EX-0001", rig.Finding.RuleId, Machines("W11-TEST"), accepted: "*")));
        rig.Evaluate();
        rig.Registers(r => With(r, Exception("EX-0002", rig.Finding.RuleId, Machines("W11-TEST"), accepted: "*")));
        Assert.Equal(Fresh, rig.Check());
        Directory.Delete(Path.Combine(rig.Plant.Folder!, "history", "exceptions"), recursive: true);
        Assert.Equal((false, false, false), rig.Check());
    }

    [Fact]
    public void Ohne_Export_zaehlen_nur_die_Register()
    {
        using var rig = new Rig();
        Directory.Delete(Path.Combine(rig.Plant.Folder!, "snapshots"), recursive: true);
        rig.Settings(p => p with { Settings = p.Settings with { UpdateMaxDays = 3650 } });
        Assert.Equal(Fresh, rig.Check());
        rig.Registers(r => With(r, Exception("EX-0001", rig.Finding.RuleId, All, accepted: "*")));
        Assert.Equal((true, false, true), rig.Check());
    }

    /// <summary>
    /// Zwei Auswertungen desselben Exports in derselben Sekunde: Die spätere ist der neueste Lauf. Vorher entschied die
    /// Prüfziffer der Lauf-ID, und nach „Neu auswerten“ galt in der Hälfte der Fälle weiter der alte.
    /// </summary>
    [Fact]
    public void Erneute_Auswertung_im_selben_Augenblick_gilt_als_neuester_Lauf()
    {
        using var rig = new Rig();
        var finding = rig.Finding;
        for (int i = 1; i <= 6; i++)
        {
            var entry = Exception("EX-000" + i, finding.RuleId, Machines(Host), accepted: finding.Actual);
            rig.Registers(r => With(r, entry));
            rig.Evaluate();
            Assert.Equal(entry.Id, rig.Latest.Results.Single(r => r.RuleId == finding.RuleId).ExceptionId);
            Assert.Equal(Fresh, rig.Check());
        }
        var id = rig.Latest.Id;
        Assert.Equal(new DateOnly(2026, 10, 18), rig.Latest.EvaluationDate);
        Assert.Equal(7, rig.Services.Plants.ListRuns(rig.Plant, Host).Count);
        Assert.Equal(rig.Clock.GetUtcNow().AddSeconds(6), rig.Latest.EvaluatedAtUtc);
        Assert.StartsWith("20261018T090006Z-", id, StringComparison.Ordinal);
    }

    /// <summary>Was frisch ausgewertet ist, ist nie veraltet – an allen Aufzeichnungen und synthetischen Exporten.</summary>
    [Fact]
    public void Frisch_ausgewertete_Exporte_sind_nicht_veraltet()
    {
        using var plant = new TempPlant();
        var services = Services();
        var sources = Directory.EnumerateFiles(RepoPaths.SyntheticFixtures, "*" + SnapshotFile.Extension)
            .Append(Path.Combine(RepoPaths.RecordedFixtures, "windows-2022-admin" + SnapshotFile.Extension)).ToList();
        var record = services.Plants.Import(plant.Plant, sources, new ImportOptions(null, null, null));
        var runs = record.Files.Select(f => services.Plants.LoadRun(plant.Plant, f.RunId!)).ToList();
        Assert.True(runs.Count > 8);
        Assert.Empty(services.Freshness.Check(plant.Plant, runs).Where(f => f.Outdated).Select(f => f.HostName));
        Assert.Empty(services.Freshness.NotReproducible(plant.Plant, runs).Select(r => r.HostName));
    }

    /// <summary>Die Oberfläche findet denselben Eintrag wie die Auswertung: genauester Bereich zuerst.</summary>
    [Fact]
    public void Eintrag_zu_Regel_und_Rechner()
    {
        var plant = TempPlant.Default();
        var registers = Set(
            [Exception("EX-0001", "NET-08", All), Exception("EX-0002", "NET-08", Groups("g-hmi")), Exception("EX-0003", "NET-01", Machines("W11-TEST"))],
            [Tailoring("TL-0001", "NET-08", Machines(Host))],
            [Measure("M-0001", "NET-08", All, Today, MeasureState.Dropped), Measure("M-0002", "NET-08", All, Today.AddDays(5))]);
        Assert.Equal("EX-0002", RegisterLookup.Exception(registers, plant, Host, "NET-08")?.Id);
        Assert.Equal("EX-0001", RegisterLookup.Exception(registers, plant, "W11-TEST", "net-08")?.Id);
        Assert.Null(RegisterLookup.Exception(registers, plant, Host, "NET-01"));
        Assert.Equal("TL-0001", RegisterLookup.Tailoring(registers, plant, Host, "NET-08")?.Id);
        Assert.Null(RegisterLookup.Tailoring(registers, plant, "W11-TEST", "NET-08"));
        Assert.Equal("M-0002", RegisterLookup.Measure(registers, plant, Host, "NET-08")?.Id);
    }
}
