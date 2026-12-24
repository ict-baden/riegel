// SPDX-License-Identifier: MIT
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Riegel.Core.Baselines;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Services;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Parsing.ParsingSamples;

namespace Riegel.Tests.Baselines;

/// <summary>
/// GPO-Sicherungen bis zur Auswertung: importieren, wie in der Anlage ablegen, wieder lesen und gegen einen Export auswerten.
/// Ein Rechner, der genau die Werte der GPO hat, erfüllt jede ihrer Vorgaben.
/// </summary>
public sealed class GpoEvaluationTests
{
    private static readonly RiegelServices Services = RiegelServices.Create(new NullPlatform(), new FixedClock());

    /// <summary>Ergebnisse der Regeln einer GPO, die nur die angegebenen Dateien enthält, nach Titel.</summary>
    private static Dictionary<string, RuleResult> Evaluate(Snapshot snapshot, byte[]? pol = null, string? inf = null, byte[]? audit = null)
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var folder = temp.Sub("gpo");
        if (pol is not null) File.WriteAllBytes(Path.Combine(folder, "registry.pol"), pol);
        if (inf is not null) File.WriteAllBytes(Path.Combine(folder, "GptTmpl.inf"), Utf16Bom(inf));
        if (audit is not null) File.WriteAllBytes(Path.Combine(folder, "audit.csv"), audit);
        PlantBaselines.Save(plant.Plant, Services.Baselines.Import(folder, "gpo", ReadLimits.Default), "en", Services.Catalogue, Services.Baselines);
        var catalogue = PlantBaselines.Catalogue(plant.Plant, Services.Catalogue, Services.Baselines);
        return Services.Runs.EvaluateOnly(snapshot, new RunOptions(Language: "en", Catalogue: catalogue)).Results
            .Where(r => r.RuleSetId == "gpo").ToDictionary(r => catalogue.Find(r.RuleId)!.Title.Get("en"));
    }

    private static string Describe(string title, RuleResult r) => $"{title}: {r.Status} {r.ReasonCode}, soll {r.Expected}, ist {r.Actual} ({string.Join("; ", r.Details ?? [])})";

    private static Snapshot Recorded(string runner) =>
        Services.Snapshots.Read(Path.Combine(RepoPaths.RecordedFixtures, runner + "-admin.snapshot.json"), ReadLimits.Default);

    // ---------------------------------------------------------------- Selbsttest an den Aufzeichnungen

    /// <summary>Die eigene Sicherheitsvorlage und Überwachungsrichtlinie eines Rechners als GPO: keine Vorgabe ist nicht erfüllt.</summary>
    [Theory]
    [InlineData("windows-2022")]
    [InlineData("windows-2025")]
    [InlineData("windows-11-arm")]
    public void Eigene_Vorlage_des_Rechners_ist_erfuellt(string runner)
    {
        var raw = Path.Combine(RepoPaths.RecordedFixtures, "raw", runner);
        var inf = Encoding.Unicode.GetString(File.ReadAllBytes(Path.Combine(raw, "secedit.inf"))[2..]);
        var results = Evaluate(Recorded(runner), inf: inf, audit: File.ReadAllBytes(Path.Combine(raw, "auditpol.csv")));
        Assert.True(results.Count > 100, results.Count.ToString());
        // Nicht erfasste Registry-Werte (z. B. unter SecurePipeServers) sind „nicht prüfbar“, nie „nicht erfüllt“
        Assert.DoesNotContain(results, r => r.Value.Status is not (ResultStatus.Pass or ResultStatus.NotCheckable));
        Assert.True(results.Count(r => r.Value.Status == ResultStatus.Pass) > 90, string.Join("\n", results.Select(r => Describe(r.Key, r.Value))));
        foreach (var key in new[] { "[System Access] NewAdministratorName", "[System Access] NewGuestName", LegalNoticeText })
            Assert.True(results[key].Status == ResultStatus.Pass, Describe(key, results[key]));
    }

    /// <summary>Alle Registry-Werte des Exports als registry.pol: jeder Typ kommt unverändert durch Import, Ablage und Vergleich.</summary>
    [Fact]
    public void Eigene_Registry_Werte_des_Rechners_sind_erfuellt()
    {
        var snapshot = Recorded("windows-2022");
        var types = new Dictionary<string, uint> { ["sz"] = 1, ["expand_sz"] = 2, ["binary"] = 3, ["dword"] = 4, ["multi_sz"] = 7, ["qword"] = 11 };
        var entries = new List<(string, string, uint, byte[])>();
        foreach (var item in snapshot.Items.Where(i => i.Key.StartsWith(@"reg:HKLM\", StringComparison.OrdinalIgnoreCase) && i.Status == ItemStatus.Ok))
            foreach (var value in item.Value!.Value.GetProperty("values").EnumerateObject())
            {
                if (value.Name.Length == 0 || !types.TryGetValue(value.Value.GetProperty("t").GetString()!, out var type)
                    || !value.Value.TryGetProperty("v", out var v) || value.Value.TryGetProperty("truncated", out _)) continue;
                var data = type switch
                {
                    3 => Convert.FromBase64String(v.GetString()!),
                    4 => Dword(v.GetUInt32()),
                    7 => MultiSz([.. v.EnumerateArray().Select(e => e.GetString()!)]),
                    11 => Qword(ulong.Parse(v.GetString()!, System.Globalization.CultureInfo.InvariantCulture)),
                    _ => Sz(v.GetString()!),
                };
                if (data.Length > 0) entries.Add((item.Key[9..], value.Name, type, data));
            }
        Assert.Equal(types.Values.Order(), entries.Select(e => e.Item3).Distinct().Order());
        var results = Evaluate(snapshot, pol: Pol([.. entries]));
        Assert.Equal(entries.Count, results.Count);
        var failed = results.Where(r => r.Value.Status != ResultStatus.Pass).Select(r => Describe(r.Key, r.Value)).ToList();
        Assert.True(failed.Count == 0, string.Join("\n", failed.Take(20)));
    }

    private static byte[] Qword(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    // ---------------------------------------------------------------- REG_BINARY

    [Fact]
    public void Binaerwert_erfuellt_nur_bei_gleichen_Bytes()
    {
        var pol = Pol((@"Software\Policies\Kunde", "Blob", 3, [1, 2, 3, 4, 5, 6]));
        RuleResult With(byte[] actual) => Evaluate(SnapshotBuilder.Windows10Ltsc2019()
            .RegistryRawValue(@"HKLM\SOFTWARE\Policies\Kunde", "Blob", "binary", Convert.ToBase64String(actual)).Build(), pol: pol).Values.Single();
        var same = With([1, 2, 3, 4, 5, 6]);
        Assert.Equal((ResultStatus.Pass, "hex:010203040506", "hex:010203040506"), (same.Status, same.Expected, same.Actual));
        Assert.Equal(ResultStatus.Fail, With([1, 2, 3, 4, 5, 7]).Status);
        Assert.Equal(ResultStatus.Fail, With([1, 2, 3, 4, 5]).Status);
    }

    // ---------------------------------------------------------------- Umbenannte Konten

    private static Snapshot WithSecedit(object systemAccess, object? modals = null)
    {
        var b = SnapshotBuilder.Windows10Ltsc2019().Parsed(ItemKeys.ParsedSecedit, new { sections = new Dictionary<string, object> { ["System Access"] = systemAccess } });
        if (modals is not null) b.Api(ItemKeys.NetUserModals, modals);
        return b.Build();
    }

    [Theory]
    [InlineData("\"Werk-Admin\"", "\"Werk-Admin\"", true)]
    [InlineData("\"Werk-Admin\"", "Werk-Admin", true)]
    [InlineData("Werk-Admin", "\"Werk-Admin\"", true)]
    [InlineData("\"Werk-Admin\"", "\"Administrator\"", false)]
    public void Umbenanntes_Konto_vergleicht_ohne_Anfuehrungszeichen(string gpo, string machine, bool pass)
    {
        var result = Evaluate(WithSecedit(new { NewAdministratorName = machine }), inf: "[System Access]\nNewAdministratorName = " + gpo + "\n").Values.Single();
        Assert.Equal((pass ? ResultStatus.Pass : ResultStatus.Fail, "Werk-Admin", machine.Trim('"')), (result.Status, result.Expected, result.Actual));
    }

    /// <summary>Baselines, die Riegel 1.0.0 abgelegt hat, tragen den Namen mit Anführungszeichen; sie gelten ohne neuen Import.</summary>
    [Theory]
    [InlineData(CheckOperator.Eq, "\"\\\"Werk-Admin\\\"\"", ResultStatus.Pass)]
    [InlineData(CheckOperator.Ne, "\"\\\"Werk-Admin\\\"\"", ResultStatus.Fail)]
    [InlineData(CheckOperator.In, "[\"x\",\"\\\"Werk-Admin\\\"\"]", ResultStatus.Pass)]
    [InlineData(CheckOperator.NotIn, "[\"\\\"Werk-Admin\\\"\"]", ResultStatus.Fail)]
    [InlineData(CheckOperator.Eq, "\"Werk-Admin\"", ResultStatus.Pass)]
    [InlineData(CheckOperator.Eq, "\"\\\"Administrator\\\"\"", ResultStatus.Fail)]
    public void Gespeicherter_Sollwert_mit_Anfuehrungszeichen_gilt(CheckOperator op, string expected, ResultStatus status)
    {
        var rule = RuleBuilder.Check("TSEC-90", "accounts").With(new SeceditCheck("System Access", "NewAdministratorName", op,
            JsonDocument.Parse(expected).RootElement, SeceditValueKind.String, WhenMissing.Fail)).Build();
        Assert.Equal(status, Evaluation.EngineHarness.Eval(rule, WithSecedit(new { NewAdministratorName = "\"Werk-Admin\"" })).Status);
    }

    // ---------------------------------------------------------------- Unbegrenzt (-1)

    [Fact]
    public void Unbegrenztes_Kennwortalter_und_Sperre_bis_zur_Entsperrung()
    {
        const string inf = "[System Access]\nMaximumPasswordAge = -1\nLockoutDuration = -1\n";
        var unlimited = Evaluate(WithSecedit(new { }, new { maxPwAgeDays = (int?)null, lockoutDurationMin = (int?)null }), inf: inf);
        Assert.Equal(2, unlimited.Count);
        Assert.All(unlimited, r => Assert.True(r.Value.Status == ResultStatus.Pass && r.Value is { Expected: "-1", Actual: "unlimited" }, Describe(r.Key, r.Value)));
        var finite = Evaluate(WithSecedit(new { }, new { maxPwAgeDays = 42, lockoutDurationMin = 30 }), inf: inf);
        Assert.All(finite, r => Assert.True(r.Value.Status == ResultStatus.Fail, Describe(r.Key, r.Value)));
    }

    public static TheoryData<AccountPolicyField, int?, CheckOperator, string, ResultStatus> Unbegrenzt()
    {
        var data = new TheoryData<AccountPolicyField, int?, CheckOperator, string, ResultStatus>();
        foreach (var field in new[] { AccountPolicyField.MaxPwAgeDays, AccountPolicyField.LockoutDurationMin })
        {
            foreach (var unlimited in new[] { "-1", "0" })
            {
                // Rechner unbegrenzt: Soll unbegrenzt ist genau das
                data.Add(field, null, CheckOperator.Eq, unlimited, ResultStatus.Pass);
                data.Add(field, null, CheckOperator.Ne, unlimited, ResultStatus.Fail);
                data.Add(field, null, CheckOperator.In, "[30," + unlimited + "]", ResultStatus.Pass);
                data.Add(field, null, CheckOperator.NotIn, "[30," + unlimited + "]", ResultStatus.Fail);
                data.Add(field, 0, CheckOperator.Eq, unlimited, ResultStatus.Pass);
                // Rechner mit 30: nicht unbegrenzt
                data.Add(field, 30, CheckOperator.Eq, unlimited, ResultStatus.Fail);
                data.Add(field, 30, CheckOperator.Ne, unlimited, ResultStatus.Pass);
                data.Add(field, 30, CheckOperator.In, "[30," + unlimited + "]", ResultStatus.Pass);
                data.Add(field, 30, CheckOperator.In, "[" + unlimited + "]", ResultStatus.Fail);
                data.Add(field, 30, CheckOperator.NotIn, "[" + unlimited + "]", ResultStatus.Pass);
            }
            // Endliche Sollwerte wie bisher
            data.Add(field, null, CheckOperator.Eq, "30", ResultStatus.Fail);
            data.Add(field, null, CheckOperator.Ne, "30", ResultStatus.Pass);
            data.Add(field, null, CheckOperator.In, "[30,60]", ResultStatus.Fail);
            data.Add(field, null, CheckOperator.NotIn, "[30,60]", ResultStatus.Pass);
            data.Add(field, null, CheckOperator.Le, "365", ResultStatus.Fail);
            data.Add(field, null, CheckOperator.Ge, "15", ResultStatus.Pass);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Unbegrenzt))]
    public void Sollwert_hoechstens_0_heisst_unbegrenzt(AccountPolicyField field, int? days, CheckOperator op, string expected, ResultStatus status)
    {
        var rule = RuleBuilder.Check("TSEC-91", "accounts").With(new AccountPolicyCheck(field, op, JsonDocument.Parse(expected).RootElement)).Build();
        var modals = new Dictionary<string, object?> { [field == AccountPolicyField.MaxPwAgeDays ? "maxPwAgeDays" : "lockoutDurationMin"] = days };
        Assert.Equal(status, Evaluation.EngineHarness.Eval(rule, WithSecedit(new { }, modals)).Status);
    }

    // ---------------------------------------------------------------- Anmeldehinweis

    private const string LegalNoticeText = @"HKLM\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeText";

    [Theory]
    [InlineData("7,", "", true)]
    [InlineData("7,Nur befugt.", "Nur befugt.", true)]
    [InlineData("7,Nur befugt.,Zweite Zeile", "Nur befugt.\r\nZweite Zeile", true)]
    [InlineData("7,Hallo\",\" Werk,Zweite\",\" Zeile", "Hallo, Werk\r\nZweite, Zeile", true)]
    [InlineData("7,\"Hallo, Werk\",Ende", "Hallo, Werk\r\nEnde", true)]
    [InlineData("7,a,,b,,", "a\r\n\r\nb\r\n\r\n", true)]
    [InlineData("7,Regeln:,  - keine Sticks ,\",\"", "Regeln:\r\n  - keine Sticks \r\n,", true)]
    [InlineData("7,Nur befugt.,Zweite Zeile", "Nur befugt.", false)]
    [InlineData("7,Nur befugt.", "", false)]
    [InlineData("1,\"Nur befugt.\"", "Nur befugt.", true)]
    public void Anmeldehinweis_steht_als_ein_Text_in_der_Registry(string value, string actual, bool pass)
    {
        var snapshot = SnapshotBuilder.Windows10Ltsc2019()
            .RegistryValue(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "legalnoticetext", RegValueType.Sz, actual).Build();
        var result = Evaluate(snapshot, inf: "[Registry Values]\nMACHINE\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\System\\LegalNoticeText=" + value + "\n")[LegalNoticeText];
        Assert.True(result.Status == (pass ? ResultStatus.Pass : ResultStatus.Fail), Describe(value, result));
    }

    [Theory]
    [InlineData("7,a,b", new[] { "a", "b" })]
    [InlineData("7,", new string[0])]
    [InlineData("7,\"a\", \"b\"", new[] { "a", "b" })]
    [InlineData("7,a\",\"b,c", new[] { "a,b", "c" })]
    [InlineData("7,a\"b,c", new[] { "a\"b", "c" })]
    public void Andere_Listen_bleiben_Listen(string value, string[] expected)
    {
        var snapshot = SnapshotBuilder.Windows10Ltsc2019().RegistryValue(@"HKLM\SOFTWARE\Policies\Kunde", "Liste", RegValueType.MultiSz, expected).Build();
        var result = Evaluate(snapshot, inf: "[Registry Values]\nMACHINE\\Software\\Policies\\Kunde\\Liste=" + value + "\n").Values.Single();
        Assert.True(result.Status == ResultStatus.Pass, Describe(value, result));
    }
}
