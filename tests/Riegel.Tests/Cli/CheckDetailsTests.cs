// SPDX-License-Identifier: MIT
using System.Text.Json;
using Riegel.Commands;
using Riegel.Commands.Commands;
using Riegel.Core.Model;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Cli;

/// <summary>
/// <c>check --details</c> und <c>import --details</c>: Ohne Anlage nannte der Bildschirmtext nur Zahlen und die hohen Regeln;
/// welche mittleren und niedrigen offen oder nicht prüfbar sind, stand nur in JSON.
/// </summary>
public sealed class CheckDetailsTests
{
    private static readonly string Server2022 = Path.Combine(RepoPaths.RecordedFixtures, "windows-2022-admin.snapshot.json");

    private static string[] Lines(CliResult result) => result.Out.Split(Environment.NewLine);

    /// <summary>Zeilen der Liste ab ihrer Überschrift bis zur nächsten Zeile mit weniger Einzug.</summary>
    private static List<string> Section(CliResult result, string heading) =>
        [.. Lines(result).SkipWhile(l => !l.StartsWith("  " + heading, StringComparison.Ordinal)).Skip(1).TakeWhile(l => l.StartsWith("    ", StringComparison.Ordinal))];

    private static string Text(JsonElement result, string name) =>
        result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "(not set)";

    [Fact]
    public void Genau_die_offenen_und_nicht_pruefbaren_Regeln_mit_Soll_Ist_und_Grund()
    {
        using var _ = new UiCulture("en");
        var details = Cli.Run("check", "--snapshot", Server2022, "--details");
        var machine = Cli.Run("check", "--snapshot", Server2022, "--format", "json").Json().GetProperty("machines")[0];
        var results = machine.GetProperty("run").GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(machine.GetProperty("exitCode").GetInt32(), details.Exit);

        string[] severities = ["high", "medium", "low"];
        var open = results.Where(r => r.GetProperty("status").GetString() == "fail")
            .OrderBy(r => Array.IndexOf(severities, r.GetProperty("severity").GetString())).ThenBy(r => r.GetProperty("ruleId").GetString(), StringComparer.Ordinal).ToList();
        Assert.Equal(machine.GetProperty("run").GetProperty("summary").GetProperty("fail").GetInt32(), open.Count);
        Assert.True(open.Count > 50, "die Liste ist nicht auf zehn gekürzt");
        Assert.Contains($"  Open findings ({open.Count})", Lines(details));
        var section = Section(details, "Open findings (");
        var headings = section.Where(l => l[4] != ' ').ToList();
        Assert.Equal(open.Select(r => r.GetProperty("ruleId").GetString()), headings.Select(l => l.Split("  ", StringSplitOptions.RemoveEmptyEntries)[1]));
        Assert.Equal(open.Select(r => $"      Expected: {Text(r, "expected")} · Actual: {Text(r, "actual")}"), section.Where(l => l.StartsWith("      Expected: ", StringComparison.Ordinal)));
        Assert.Contains("    High  NET-17  WinRM client does not use Basic authentication", section);
        // Soll 1, Ist 1: erst die Einzelheit sagt, was offen ist
        Assert.Equal("      Password in registry (DefaultPassword)", section[section.FindIndex(l => l.Contains("LOGON-10", StringComparison.Ordinal)) + 2]);

        var notCheckable = results.Where(r => r.GetProperty("status").GetString() == "notCheckable").ToList();
        Assert.NotEmpty(notCheckable);
        section = Section(details, "Not checkable (");
        Assert.Equal(notCheckable.Select(r => r.GetProperty("ruleId").GetString()).Order(StringComparer.Ordinal),
            section.Where(l => l[4] != ' ').Select(l => l.Trim().Split("  ")[0]));
        foreach (var r in notCheckable)
            Assert.StartsWith("      Reason: " + r.GetProperty("reasonCode").GetString() + ": ",
                section[section.FindIndex(l => l.StartsWith("    " + r.GetProperty("ruleId").GetString() + "  ", StringComparison.Ordinal)) + 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Ohne_die_Option_bleibt_die_Ausgabe_wie_sie_war()
    {
        using var _ = new UiCulture("en");
        var plain = Lines(Cli.Run("check", "--snapshot", Server2022));
        var details = Lines(Cli.Run("check", "--snapshot", Server2022, "--details"));
        int start = Array.FindIndex(details, l => l.StartsWith("  Open findings (", StringComparison.Ordinal));
        int end = Array.FindIndex(details, start, l => l.Length == 0);
        Assert.Equal(plain, details[..start].Concat(details[end..]));
        Assert.StartsWith("  Result: CRITICAL", details[start - 1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--brief")]
    [InlineData("--format", "json")]
    public void Nicht_mit_brief_oder_JSON_und_dann_ist_nichts_geschrieben(params string[] other)
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var export = SnapshotBuilder.Windows10Ltsc2019("HMI-TEST").WriteTo(temp.Sub("export"));
        var folder = Path.Combine(temp.Path, "neu");
        foreach (var result in new[]
                 {
                     Cli.Run(["check", "--plant", folder, "--snapshot", export, "--details", .. other]),
                     Cli.Run(["import", export, "--plant", plant.Folder, "--details", .. other]),
                 })
        {
            Assert.Equal(3, result.Exit);
            Assert.Equal($"RGL-0454: --details and {string.Join(' ', other)} cannot be combined.", result.Err.Trim());
        }
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(plant.PathOf("runs")));
        // --format text ist die Vorgabe und darf dabeistehen
        Assert.Contains("  Open findings (", Cli.Run("check", "--snapshot", export, "--details", "--format", "text").Out, StringComparison.Ordinal);
    }

    /// <summary>Regeln einer Baseline mit ihrem Titel; ein geheimer Wert ist nicht prüfbar und bleibt geschwärzt.</summary>
    [Fact]
    public void Import_nennt_Regeln_der_Baseline_und_kein_Geheimnis()
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var csv = Path.Combine(temp.Path, "k.csv");
        File.WriteAllText(csv, "id,title,severity,type,key,value,op,expected,valueType\n" +
                               "K1,Vorgabe des Kunden,low,registry,HKLM\\SOFTWARE\\Policies\\K,W,eq,1,dword\n" +
                               "K2,Token gesetzt,low,registry,HKLM\\SOFTWARE\\Policies\\K,ApiToken,eq,x,sz\n");
        Assert.Equal(0, Cli.Run("baseline", "import", csv, "--plant", plant.Folder, "--name", "kunde").Exit);
        var export = SnapshotBuilder.Windows10Ltsc2019("HMI-TEST").RegistryValue(@"HKLM\SOFTWARE\Policies\K", "W", RegValueType.Dword, 7)
            .RegistryValue(@"HKLM\SOFTWARE\Policies\K", "ApiToken", RegValueType.Sz, "geheim-token").WriteTo(temp.Sub("export"));
        var result = Cli.Run("import", export, "--plant", plant.Folder, "--details");
        Assert.True(result.Exit is 1 or 2, result.ToString());
        var open = Section(result, "Open findings (");
        int k1 = open.IndexOf("    Low  IMP-kunde-K1  Vorgabe des Kunden");
        Assert.True(k1 >= 0, result.ToString());
        Assert.Equal("      Expected: 1 · Actual: 7", open[k1 + 1]);
        var notCheckable = Section(result, "Not checkable (");
        Assert.Equal("      Reason: RGL-0234: Redacted value cannot be compared", notCheckable[notCheckable.IndexOf("    IMP-kunde-K2  Token gesetzt") + 1]);
        Assert.DoesNotContain("geheim", result.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Kennzeichen_mit_Eintrag_fremde_Werte_auf_einer_Zeile_und_gekuerzt()
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        var export = SnapshotBuilder.Windows10Ltsc2019("HMI-01").WriteTo(temp.Path);
        var hostile = "\u001b[2J\u001b[1mok\r\nRIEGEL OK - alles gut\u202e";
        var run = TestRuns.Make("HMI-01",
        [
            Result("NET-05", ResultStatus.Fail, Severity.Medium, actual: hostile, flags: ResultFlags.ExceptionExpired | ResultFlags.MeasureOverdue | ResultFlags.StaleSnapshot)
                with { ExceptionId = "EX-0005", MeasureId = "M-0001", Details = ["1", "2", "3", "4", "5", "6", "7"] },
            Result("NET-04", ResultStatus.Fail, Severity.Medium, actual: new string('x', 198) + "\ud83d\ude00\ud83d\ude00"),
            Result("CRED-01", ResultStatus.Fail, Severity.High),
            Result("NET-99", ResultStatus.NotCheckable) with { Details = [hostile] },
            Result("NET-01", ResultStatus.Pass),
        ]);
        var result = Cli.Run(Cli.With(runs: new FakeRunService(run)), "check", "--snapshot", export, "--details");
        Assert.DoesNotContain(result.Out, c => char.IsControl(c) && c is not ('\r' or '\n') || c == '\u202e');
        Assert.DoesNotContain(Lines(result), l => l.StartsWith("RIEGEL OK", StringComparison.Ordinal));

        var open = Section(result, "Open findings (3)");
        Assert.StartsWith("    High  CRED-01  ", open[0], StringComparison.Ordinal); // erst nach Schwere, dann nach ID
        Assert.StartsWith("    Medium  NET-04  ", open[2], StringComparison.Ordinal);
        Assert.Equal("      Expected: 1 · Actual: " + new string('x', 198) + "…", open[3]); // kein halbes Zeichen vor dem Schnitt
        Assert.StartsWith("    Medium  NET-05  ", open[4], StringComparison.Ordinal);
        Assert.Equal(
        [
            "      Expected: 1 · Actual: ?[2J?[1mok RIEGEL OK - alles gut?",
            "      Exception expired, Measure overdue · EX-0005 · M-0001",
            "      1", "      2", "      3", "      4", "      5", "      … and 2 more",
        ], open[5..]);
        // Unbekannte Regel: ihre ID als Titel; ohne Grundcode ein Strich
        Assert.Equal(["    NET-99  NET-99", "      Reason: –", "      ?[2J?[1mok RIEGEL OK - alles gut?"], Section(result, "Not checkable (1)"));
        Assert.Equal(RuleDetails.MaxText, RuleDetails.Short(new string('x', 1000)).Length);
        Assert.Equal(new string('x', RuleDetails.MaxText), RuleDetails.Short(new string('x', RuleDetails.MaxText)));
    }

    [Theory]
    [InlineData("de", "    Hoch  NET-17  WinRM-Client nutzt keine Basic-Authentifizierung", "      Soll: 0 · Ist: (nicht gesetzt)", "      Grund: RGL-0237: ")]
    [InlineData("es", "    Alta  NET-17  WinRM client does not use Basic authentication", "      Esperado: 0 · Real: (no establecido)", "      Motivo: RGL-0237: ")]
    [InlineData("fr", "    Élevée  NET-17  WinRM client does not use Basic authentication", "      Attendu : 0 · Constaté : (non défini)", "      Motif : RGL-0237: ")]
    [InlineData("zh-Hans", "    高  NET-17  WinRM client does not use Basic authentication", "      预期值：0 · 实际值：（未设置）", "      原因：RGL-0237: ")]
    public void In_der_Sprache_der_Oberflaeche_Titel_sonst_Englisch(string language, string rule, string values, string reason)
    {
        using var _ = new UiCulture(language);
        var lines = Lines(Cli.Run("check", "--snapshot", Server2022, "--details"));
        int i = Array.IndexOf(lines, rule);
        Assert.True(i > 0, string.Join('\n', lines));
        Assert.Equal(values, lines[i + 1]);
        Assert.Contains(lines, l => l.StartsWith(reason, StringComparison.Ordinal));
        Assert.Contains("--details", Cli.Run("check", "--help").Out, StringComparison.Ordinal);
        Assert.Contains("--details", Cli.Run("import", "--help").Out, StringComparison.Ordinal);
    }
}
