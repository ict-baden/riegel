// SPDX-License-Identifier: MIT
using Riegel.Core.Baselines;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;
using Riegel.Core.Services;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Baselines;

/// <summary>
/// Ablegen von Baselines in der Anlage: Was angenommen wird, lässt sich danach auch lesen und mit dem Katalog verbinden.
/// Vorher nahm der Import Regeln an, an denen danach jeder Befehl der Anlage scheiterte (RGL-0203).
/// </summary>
public sealed class PlantBaselinesTests
{
    private static readonly RiegelServices Services = RiegelServices.Create(new NullPlatform(), new FixedClock());

    private const string Header = "id,title,severity,type,key,value,op,expected,valueType\n";

    private static string Csv(TempFolder temp, string rows)
    {
        var path = Path.Combine(temp.Path, Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, Header + rows);
        return path;
    }

    private static string Json(TempFolder temp, params BaselineRule[] rules)
    {
        var path = Path.Combine(temp.Path, Guid.NewGuid().ToString("N") + ".json");
        RiegelJson.WriteFile(path, new BaselineFile(SchemaIds.Baseline, "kunde", "Kunde", null, null, null, null, rules));
        return path;
    }

    private static string Save(Plant plant, string source, string name = "kunde", bool replace = false) =>
        PlantBaselines.Save(plant, Services.Baselines.Import(source, name, ReadLimits.Default), "en", Services.Catalogue, Services.Baselines, replace);

    private static BaselineRule Reg(string id, RegValueType type, CheckOperator op, System.Text.Json.JsonElement expected) =>
        new(id, "Vorgabe", null, null, new RegistryCheck(@"HKLM\SOFTWARE\Policies\Kunde", "W", type, null, op, expected, WhenMissing.Fail, null, null, null), null, null);

    private static string[] Stored(TempPlant plant) => Directory.Exists(plant.PathOf("baselines")) ? Directory.GetFiles(plant.PathOf("baselines")) : [];

    [Fact]
    public void Was_die_Pruefung_des_Katalogs_ablehnt_wird_nicht_gespeichert()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        foreach (var (rule, code) in new[]
                 {
                     (Reg("K1", RegValueType.MultiSz, CheckOperator.In, JsonValues.Texts(["a", "b"])), RglCodesEngine.OperatorMismatch),
                     // So legte Riegel 1.0.0 REG_BINARY aus einer GPO ab: base64 statt Hex
                     (Reg("K1", RegValueType.Binary, CheckOperator.Eq, JsonValues.Text("AQIDBAUG")), RglCodesEngine.OperatorMismatch),
                     (new BaselineRule("K1", "Dienst", null, null, new ServiceCheck("Spooler", ["Aus"], null, AbsentOutcome.Pass), null, null), RglCodesEngine.InvalidRule),
                 })
        {
            var e = Assert.Throws<RiegelException>(() => Save(plant.Plant, Json(temp, rule)));
            Assert.True(e.Code == code, e.ToString());
            Assert.Contains("IMP-kunde-K1", e.Message, StringComparison.Ordinal);
            Assert.Empty(Stored(plant));
        }
    }

    /// <summary>Auch eine abgelegte Datei, die sich nicht lesen lässt, nennt der Fehler mit ihrer ID und dem Ausweg.</summary>
    [Fact]
    public void Unlesbare_abgelegte_Baseline_nennt_ihre_ID()
    {
        using var plant = new TempPlant();
        Directory.CreateDirectory(plant.PathOf("baselines"));
        File.WriteAllText(plant.PathOf("baselines/kaputt.json"), "{ kein JSON");
        var e = Assert.Throws<RiegelException>(() => PlantBaselines.Catalogue(plant.Plant, Services.Catalogue, Services.Baselines));
        Assert.Equal(RglCodesCommon.InvalidJson, e.Code);
        Assert.Contains("baseline remove kaputt", e.Message, StringComparison.Ordinal);
        Assert.True(PlantBaselines.Remove(plant.Plant, "kaputt"));
    }

    [Fact]
    public void Gleiche_Quelle_ergibt_denselben_Inhalt_auch_nach_dem_Ablegen()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        ImportedBaseline Import(string path, string name = "kunde") => Services.Baselines.Import(path, name, ReadLimits.Default);
        var one = Csv(temp, "K1,Vorgabe,high,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,eq,0x1,dword\n");
        PlantBaselines.Save(plant.Plant, Import(one), "de", Services.Catalogue, Services.Baselines);
        var stored = PlantBaselines.List(plant.Plant).Single();
        Assert.True(PlantBaselines.IsSame(stored, Import(one)));
        Assert.False(PlantBaselines.IsSame(stored, Import(Csv(temp, "K1,Vorgabe,high,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,eq,2,dword\n"))));
        // Gleiche Quelle, aber eine frühere Version legte sie anders ab: nicht dasselbe, ein neuer Import soll sie ersetzen können
        Assert.False(PlantBaselines.IsSame(stored with { Rules = [stored.Rules[0] with { Severity = Severity.Low }] }, Import(one)));

        var renamed = PlantBaselines.Rename(Import(one), "Kunde Ä");
        Assert.Equal(("kunde-ae", "Kunde Ä"), (renamed.Baseline.Id, renamed.Baseline.Name));
        Assert.Equal(("IMP-kunde-ae-K1", "kunde-ae"), (renamed.Rules.Single().Id, renamed.Rules.Single().RuleSetId));
    }

    [Fact]
    public void Was_die_abgelegte_Datei_nicht_mehr_lesbar_machte_wird_nicht_gespeichert()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        // Ein Wertname mit Steuerzeichen käme durch den GPO-Import, als Titel der abgelegten Datei aber nicht mehr
        var gpo = temp.Sub("gpo");
        File.WriteAllBytes(Path.Combine(gpo, "registry.pol"), Parsing.ParsingSamples.Pol((@"Software\Policies\Kunde", "W\u0001", 4, Parsing.ParsingSamples.Dword(1))));
        Assert.Equal(RglCodesParsing.BaselineInvalid, Assert.Throws<RiegelException>(() => Save(plant.Plant, gpo)).Code);
        // Aus einer kleinen Quelle wird eine größere Datei als beim Lesen erlaubt
        var csv = Csv(temp, string.Concat(Enumerable.Range(0, 30).Select(i => $"K{i},Vorgabe,,registry,HKLM\\SOFTWARE\\A,W{i},eq,1,dword\n")));
        var limits = ReadLimits.Default with { MaxBaselineCsvBytes = 4096 };
        var imported = Services.Baselines.Import(csv, "kunde", limits);
        Assert.Equal(RglCodesParsing.BaselineTooLarge,
            Assert.Throws<RiegelException>(() => PlantBaselines.Save(plant.Plant, imported, "en", Services.Catalogue, Services.Baselines, limits: limits)).Code);
        Assert.Empty(Stored(plant));
    }

    public static TheoryData<string, string> OperatorenUndTypen()
    {
        var data = new TheoryData<string, string>();
        foreach (var op in new[] { "", "eq", "ne", "lt", "le", "gt", "ge", "in", "notIn", "bitsSet", "bitsClear", "containsAll", "containsNone", "exists", "notExists" })
            foreach (var type in new[] { "dword", "qword", "sz", "expand_sz", "multi_sz" }) data.Add(op, type);
        return data;
    }

    /// <summary>Jedes Paar aus Operator und Typ der CSV-Vorlage: abgelehnt mit Zeile und Spalte, oder in der Anlage auswertbar.</summary>
    [Theory]
    [MemberData(nameof(OperatorenUndTypen))]
    public void Was_die_CSV_annimmt_laesst_sich_verbinden(string op, string type)
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        int accepted = 0;
        foreach (var expected in new[] { "", "1", "1;2", "0x10", "a;b" })
        {
            var csv = Csv(temp, $"K1,Vorgabe,,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,{op},{expected},{type}\n");
            ImportedBaseline imported;
            try { imported = Services.Baselines.Import(csv, "kunde", ReadLimits.Default); }
            catch (RiegelException e)
            {
                Assert.True(e.Code == RglCodesParsing.BaselineCsvInvalid, e.ToString());
                continue;
            }
            PlantBaselines.Save(plant.Plant, imported, "en", Services.Catalogue, Services.Baselines, replace: true);
            Assert.NotNull(PlantBaselines.Catalogue(plant.Plant, Services.Catalogue, Services.Baselines).Find("IMP-kunde-K1"));
            accepted++;
        }
        bool possible = (op, type) switch
        {
            ("lt" or "le" or "gt" or "ge" or "bitsSet" or "bitsClear", not ("dword" or "qword")) => false,
            ("in" or "notIn", "multi_sz") => false,
            ("containsAll" or "containsNone", not "multi_sz") => false,
            _ => true,
        };
        Assert.Equal(possible, accepted > 0);
    }

    [Theory]
    [InlineData("SeFoo", false)]
    [InlineData("SeDebugPrivilege", true)]
    [InlineData("SeNetworkLogonRight", true)]
    public void Rechte_wie_in_der_Pruefung_des_Katalogs(string right, bool valid)
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var csv = Csv(temp, $"K1,Recht,,userRight,{right},,onlyFrom,S-1-5-32-544,\n");
        if (valid) Save(plant.Plant, csv);
        else Assert.Equal(RglCodesParsing.BaselineCsvInvalid, Assert.Throws<RiegelException>(() => Save(plant.Plant, csv)).Code);
    }

    [Fact]
    public void Ablegen_ersetzen_und_entfernen()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var first = Csv(temp, "K1,Vorgabe,,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,eq,1,dword\n");
        var second = Csv(temp, "K9,Vorgabe,,registry,HKLM\\SOFTWARE\\Policies\\Kunde,W,eq,1,dword\n");
        var path = Save(plant.Plant, first);
        Assert.Equal(plant.PathOf("baselines/kunde.json"), path);
        Assert.Equal(RglCodesCommon.AlreadyExists, Assert.Throws<RiegelException>(() => Save(plant.Plant, second)).Code);
        Assert.Equal("K1", PlantBaselines.List(plant.Plant).Single().Rules.Single().Id);
        Assert.Equal(path, Save(plant.Plant, second, replace: true));
        Assert.Equal("K9", PlantBaselines.List(plant.Plant).Single().Rules.Single().Id);
        Assert.False(PlantBaselines.Remove(plant.Plant, @"..\riegel-plant"));
        Assert.False(PlantBaselines.Remove(plant.Plant, "andere"));
        Assert.True(PlantBaselines.Remove(plant.Plant, "kunde"));
        Assert.Empty(Stored(plant));
        Assert.Same(Services.Catalogue.LoadEmbedded(), PlantBaselines.Catalogue(plant.Plant, Services.Catalogue, Services.Baselines));
    }

    /// <summary>Dateinamen der Oberfläche bis 1.0.0 („--“ zusammengefasst) zählen nur für die Baseline, die darin steht.</summary>
    [Fact]
    public void Dateien_alter_Versionen_und_reservierte_Namen()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        Directory.CreateDirectory(plant.PathOf("baselines"));
        RiegelJson.WriteFile(plant.PathOf("baselines/a-b.json"), new BaselineFile(SchemaIds.Baseline, "a--b", "Alt", null, null, null, null, []));
        Assert.False(PlantBaselines.Remove(plant.Plant, "a---b"));
        Assert.True(PlantBaselines.Remove(plant.Plant, "a--b"));
        Assert.Equal(plant.PathOf("baselines/_con.json"), Save(plant.Plant, Csv(temp, "K1,Vorgabe,,registry,HKLM\\SOFTWARE\\A,W,eq,1,dword\n"), "con"));
        Assert.True(PlantBaselines.Remove(plant.Plant, "con"));
        Assert.Empty(Stored(plant));
    }

    [Fact]
    public void Leere_Regeln_in_einer_JSON_Baseline_sind_ein_Fehler_kein_Absturz()
    {
        using var temp = new TempFolder();
        foreach (var rules in new[] { "[null]", "[{\"title\":\"T\"}]", "[{\"title\":\"T\",\"check\":null}]", "[{\"title\":\"T\",\"check\":{\"type\":\"not\",\"check\":null}}]" })
        {
            var path = Path.Combine(temp.Path, "leer.json");
            File.WriteAllText(path, "{\"schema\":\"riegel.baseline/1\",\"id\":\"k\",\"name\":\"K\",\"rules\":" + rules + "}");
            var e = Assert.Throws<RiegelException>(() => Services.Baselines.Import(path, "", ReadLimits.Default));
            Assert.True(e.Code is RglCodesParsing.BaselineInvalid or RglCodesCommon.InvalidJson, rules + ": " + e);
        }
        var noId = Path.Combine(temp.Path, "ohne-id.json");
        File.WriteAllText(noId, "{\"schema\":\"riegel.baseline/1\",\"name\":\"K\",\"rules\":[]}");
        Assert.Equal(RglCodesParsing.BaselineIdInvalid, Assert.Throws<RiegelException>(() => Services.Baselines.Import(noId, "", ReadLimits.Default)).Code);
    }

    /// <summary>
    /// Jede Prüfart ohne ein einziges Feld: ein RGL-Fehler beim Import oder beim Ablegen – oder, wo Vorgabewerte genügen
    /// (firewallProfile, deviceGuard …), in der Anlage auswertbar.
    /// </summary>
    [Fact]
    public void Fehlende_Pflichtfelder_sind_ein_Fehler_kein_Absturz()
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        foreach (var type in new[] { "registry", "registryEffective", "secedit", "accountPolicy", "auditSubcategory", "userRight", "service", "feature", "wmiProperty",
                     "defenderSetting", "asrRule", "firewallProfile", "firewallExposure", "deviceGuard", "localAccount", "localAccounts", "localGroup", "inventory",
                     "firstOf", "allOf", "anyOf", "noneOf", "not" })
        {
            var path = Path.Combine(temp.Path, "leer.json");
            File.WriteAllText(path, "{\"schema\":\"riegel.baseline/1\",\"id\":\"k\",\"name\":\"K\",\"rules\":[{\"title\":\"T\",\"check\":{\"type\":\"" + type + "\"}}]}");
            var e = Record.Exception(() => Save(plant.Plant, path));
            Assert.True(e is null or RiegelException, type + ": " + e);
            Assert.Equal(e is null, Stored(plant).Length == 1);
            Assert.NotNull(PlantBaselines.Catalogue(plant.Plant, Services.Catalogue, Services.Baselines));
            PlantBaselines.Remove(plant.Plant, "k");
        }
    }
}
