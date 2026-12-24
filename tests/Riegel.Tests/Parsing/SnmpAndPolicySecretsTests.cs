// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;
using Riegel.Core.Baselines;
using Riegel.Core.Evidence;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;
using Riegel.Core.Services;
using Riegel.Tests.Evaluation;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Parsing.ParsingSamples;

namespace Riegel.Tests.Parsing;

/// <summary>
/// Geheimnisse, die nicht am Wertnamen zu erkennen sind: SNMP-Communities (der Dienst führt sie als Wertnamen, die
/// Gruppenrichtlinie SNMP.admx als Text unter „1“, „2“ …) und Einträge im gpresult-XML, die nicht als RegistrySetting dastehen.
/// </summary>
public sealed class SnmpAndPolicySecretsTests
{
    private const string PolicyKey = @"SOFTWARE\Policies\SNMP\Parameters\ValidCommunities";
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\SNMP\Parameters\ValidCommunities";
    private const string Secret = "geheime-community";

    private static readonly RiegelServices Services = RiegelServices.Create(new NullPlatform(), new FixedClock());

    private static JsonElement Values(Snapshot s, string key) =>
        s.Items.Single(i => ItemKeys.Same(i.Key, @"reg:HKLM\" + key)).Value!.Value.GetProperty("values");

    [Fact]
    public void Leser_schwaerzt_beide_Formen_im_Export()
    {
        using var temp = new TempFolder();
        var path = Collected()
            .RegistryValue(@"HKLM\" + PolicyKey, "1", RegValueType.Sz, Secret)
            .RegistryValue(@"HKLM\" + ServiceKey, Secret, RegValueType.Dword, 4)
            .WriteTo(temp.Path);
        var read = Services.Snapshots.Read(path, ReadLimits.Default);
        Assert.DoesNotContain(Secret, RiegelJson.Serialize(read), StringComparison.Ordinal);
        var policy = Values(read, PolicyKey).GetProperty("redacted-1");
        Assert.True(policy.GetProperty("redacted").GetBoolean());
        Assert.False(policy.GetProperty("empty").GetBoolean());
        // Die Rechte sind kein Geheimnis
        Assert.Equal(4, Values(read, ServiceKey).GetProperty("redacted-1").GetProperty("v").GetInt32());
    }

    [Fact]
    public void Registry_pol_ohne_Communities()
    {
        var bytes = Pol(
            (PolicyKey, "**delvals.", 1, Sz(" ")),
            (PolicyKey, "1", 1, Sz(Secret)),
            (PolicyKey, Secret, 4, Dword(8)),
            (PolicyKey, "**del." + Secret, 1, Sz(" ")),
            (PolicyKey, "**soft." + Secret, 1, Sz(Secret)),
            (PolicyKey, "**DeleteValues", 1, Sz(Secret + ";public")),
            (@"Software\Policies\Beispiel", "**soft.ApiToken", 1, Sz(Secret)),
            (@"Software\Policies\Beispiel", "ApiToken", 0, Sz(Secret)),
            (@"Software\Policies\Beispiel", "Text", 1, Sz("bleibt")));
        var entries = RegistryPolParser.Parse(bytes, "Registry.pol", 100);
        Assert.DoesNotContain(Secret, RegistryPolParser.ToParsedItem(entries, 4096).GetRawText(), StringComparison.Ordinal);
        var clean = RegistryPolParser.Redact(bytes, entries);
        Assert.NotNull(clean);
        Assert.DoesNotContain(Secret, Encoding.Unicode.GetString(clean), StringComparison.Ordinal);
        var again = RegistryPolParser.Parse(clean, "Registry.pol", 100);
        Assert.Equal(["**delvals.", "redacted-1", "redacted-2", "**del.redacted-3", "**soft.redacted-4", "**DeleteValues", "**soft.ApiToken", "ApiToken", "Text"],
            again.Select(e => e.ValueName));
        Assert.Equal(Dword(8), again[2].Data);
        Assert.Equal(Sz("bleibt"), again[^1].Data);
        // Ein zweites Mal ändert nichts
        Assert.Null(RegistryPolParser.Redact(clean, again));
    }

    [Fact]
    public void Bordmittel_Paket_ohne_Communities()
    {
        using var temp = new TempFolder();
        var bundle = BundleCopy.Create(temp);
        BundleCopy.WriteReg(bundle, "90-snmp.reg", "Windows Registry Editor Version 5.00\r\n\r\n"
            + @"[HKEY_LOCAL_MACHINE\" + PolicyKey + "]\r\n\"1\"=\"" + Secret + "\"\r\n\r\n"
            + @"[HKEY_LOCAL_MACHINE\" + ServiceKey + "]\r\n\"" + Secret + "\"=dword:00000004\r\n\r\n");
        var read = Services.Snapshots.FromBuiltinBundle(bundle, ReadLimits.Default);
        Assert.DoesNotContain(Secret, RiegelJson.Serialize(read), StringComparison.Ordinal);
        Assert.True(Values(read, PolicyKey).GetProperty("redacted-1").GetProperty("redacted").GetBoolean());
        Assert.Equal(4, Values(read, ServiceKey).GetProperty("redacted-1").GetProperty("v").GetInt32());
    }

    [Fact]
    public void Sicherheitsvorlage_ohne_Communities_und_ohne_Werte_mit_unlesbarem_Typ()
    {
        var text = "[Registry Values]\r\nMACHINE\\" + ServiceKey + "\\" + Secret + "=4,4\r\nMACHINE\\" + PolicyKey + "\\1=1,\"" + Secret + "\"\r\n"
            + "MACHINE\\Software\\Beispiel\\Passphrase=" + Secret + "\r\nMACHINE\\System\\CurrentControlSet\\Control\\Lsa\\NoLMHash=4,1\r\n";
        Assert.DoesNotContain(Secret, SeceditParser.ToParsedItem(SeceditParser.Parse(text, "inf", 4096)).GetRawText(), StringComparison.Ordinal);
        var clean = SeceditParser.RedactText(text);
        Assert.Equal("[Registry Values]\r\nMACHINE\\" + ServiceKey + "\\redacted-1=4,4\r\nMACHINE\\" + PolicyKey + "\\redacted-2=1,\r\n"
            + "MACHINE\\Software\\Beispiel\\Passphrase=\r\nMACHINE\\System\\CurrentControlSet\\Control\\Lsa\\NoLMHash=4,1\r\n", clean);
        Assert.Null(SeceditParser.RedactText(clean!));
    }

    // ---------------------------------------------------------------- gpresult

    private const string Gpo = GpresultAndFirewallTests.DomainGpoId;

    private static string Preferences(string inner) => Gpresult([("Linie-3-Basis", Gpo)],
        "    <ExtensionData>\n      <Extension xmlns:q2=\"http://www.microsoft.com/GroupPolicy/Settings/Windows/Registry\" xsi:type=\"q2:RegistrySettings\""
        + " xmlns=\"http://www.microsoft.com/GroupPolicy/Settings\">" + inner + "</Extension>\n    </ExtensionData>\n");

    /// <summary>Gruppenrichtlinien-Einstellungen: Name, Wert und Kennwörter stehen in Attributen (Form nach [MS-GPPREF], nachgebaut).</summary>
    [Theory]
    [InlineData("<q2:Registry name=\"DefaultPassword\" status=\"DefaultPassword\"><q2:Properties hive=\"HKEY_LOCAL_MACHINE\" key=\"SOFTWARE\\Beispiel\" name=\"DefaultPassword\" type=\"REG_SZ\" value=\"geheim\"/></q2:Registry>")]
    [InlineData("<q2:Registry name=\"Tokens\"><q2:Properties key=\"SOFTWARE\\Beispiel\" name=\"Tokens\" type=\"REG_MULTI_SZ\" value=\"geheim x\"><q2:Values><q2:Value>geheim</q2:Value></q2:Values></q2:Properties></q2:Registry>")]
    [InlineData("<q2:Registry name=\"geheim\" status=\"geheim\"><q2:Properties key=\"SYSTEM\\CurrentControlSet\\Services\\SNMP\\Parameters\\ValidCommunities\" name=\"geheim\" type=\"REG_DWORD\" value=\"00000004\"/></q2:Registry>")]
    [InlineData("<q2:EnvironmentVariable name=\"API_TOKEN\" status=\"API_TOKEN = geheim\"><q2:Properties action=\"U\" name=\"API_TOKEN\" value=\"geheim\"/></q2:EnvironmentVariable>")]
    [InlineData("<q2:Ini name=\"Password\" status=\"Password\"><q2:Properties path=\"C:\\x.ini\" section=\"s\" property=\"Password\" value=\"geheim\"/></q2:Ini>")]
    [InlineData("<q2:User name=\"Wartung\"><q2:Properties userName=\"Wartung\" cpassword=\"geheim\"/></q2:User>")]
    public void Gruppenrichtlinien_Einstellungen_ohne_Geheimnisse(string setting)
    {
        var clean = GpresultParser.Redact(Preferences(setting), "gpresult.xml", 1 << 20);
        Assert.NotNull(clean);
        Assert.DoesNotContain("geheim", clean, StringComparison.Ordinal);
        Assert.Null(GpresultParser.Redact(clean, "gpresult.xml", 1 << 20));
        GpresultParser.Parse(clean, "gpresult.xml", 1 << 20);
    }

    [Fact]
    public void Andere_Einstellungen_und_Zahlen_bleiben_lesbar()
    {
        Assert.Null(GpresultParser.Redact(Preferences(
            "<q2:Registry name=\"Server\"><q2:Properties key=\"SOFTWARE\\Beispiel\" name=\"Server\" type=\"REG_SZ\" value=\"srv\"/></q2:Registry>"
            + "<q2:Registry name=\"LimitBlankPasswordUse\"><q2:Properties key=\"SYSTEM\\Lsa\" name=\"LimitBlankPasswordUse\" type=\"REG_DWORD\" value=\"00000001\"/></q2:Registry>"),
            "gpresult.xml", 1 << 20));
    }

    /// <summary>Administrative Vorlagen: Das XML nennt nur Beschriftungen, in der Sprache des Rechners.</summary>
    [Theory]
    [InlineData("Communities", "Network/SNMP", "Communities")]
    [InlineData("Communitys", "Netzwerk/SNMP", "Communitys")]
    [InlineData("Proxy", "Beispiel", "Kennwort des Proxys")]
    [InlineData("Enrollment token", "Example", "Value")]
    public void Richtlinien_mit_geheim_klingender_Beschriftung_ohne_Texte(string name, string category, string part)
    {
        string Xml(string n, string c, string p) => Gpresult([("Linie-3-Basis", Gpo)], Extension("RegistrySettings", RegistryNs,
            "<q1:Policy>" + GpoRef(Gpo) + $"<q1:Name>{n}</q1:Name><q1:State>Enabled</q1:State><q1:Category>{c}</q1:Category>"
            + $"<q1:ListBox><q1:Name>{p}</q1:Name><q1:State>Enabled</q1:State><q1:Value><q1:Element><q1:Data>geheim</q1:Data></q1:Element></q1:Value></q1:ListBox>"
            + $"<q1:EditText><q1:Name>{p}</q1:Name><q1:State>Enabled</q1:State><q1:Value>geheim</q1:Value></q1:EditText></q1:Policy>"));
        var clean = GpresultParser.Redact(Xml(name, category, part), "gpresult.xml", 1 << 20);
        Assert.NotNull(clean);
        Assert.DoesNotContain("geheim", clean, StringComparison.Ordinal);
        Assert.Equal([name], GpresultParser.Parse(clean, "gpresult.xml", 1 << 20).Policies.Select(p => p.Name));
        Assert.Null(GpresultParser.Redact(Xml("Startseite", "Beispiel", "Adresse"), "gpresult.xml", 1 << 20));
    }

    [Fact]
    public void Registry_Einstellung_unter_ValidCommunities_verliert_Text_und_Namen()
    {
        var clean = GpresultParser.Redact(Gpresult([("Linie-3-Basis", Gpo)], Extension("RegistrySettings", RegistryNs,
            RegistrySetting(Gpo, PolicyKey, "1", Secret), RegistrySetting(Gpo, ServiceKey, Secret))), "gpresult.xml", 1 << 20);
        Assert.NotNull(clean);
        Assert.DoesNotContain(Secret, clean, StringComparison.Ordinal);
        Assert.Equal(["redacted-1", "redacted-2"], GpresultParser.Parse(clean, "gpresult.xml", 1 << 20).Registry.Select(r => r.Value));
        Assert.Null(GpresultParser.Redact(clean, "gpresult.xml", 1 << 20));
    }

    // ---------------------------------------------------------------- Auswertung und Baselines

    private static RegistryCheck Community(CheckOperator op, object? expected = null) => new(@"HKLM\" + PolicyKey, "public", RegValueType.Sz, null, op,
        expected is null ? null : JsonSerializer.SerializeToElement(expected), WhenMissing.Fail, null, null, null);

    private static Rule Rule(CheckSpec check) => RuleBuilder.Check("NET-99").With(check).Build();

    /// <summary>„public darf nicht vorkommen“ galt immer als erfüllt, weil der Name geschwärzt ist und deshalb als nicht vorhanden zählte.</summary>
    [Fact]
    public void Vorgaben_zu_einzelnen_Communities_sind_nicht_pruefbar()
    {
        var with = SnapshotBuilder.Windows11Workgroup().RegistryValue(@"HKLM\" + PolicyKey, "redacted-1", RegValueType.Dword, 4).Build();
        var result = EngineHarness.Eval(Rule(Community(CheckOperator.NotExists)), with);
        Assert.Equal((ResultStatus.NotCheckable, "RGL-0234"), (result.Status, result.ReasonCode));
        // Ohne Communities ist das Fehlen bewiesen
        var without = SnapshotBuilder.Windows11Workgroup().RegistryKey(@"HKLM\" + PolicyKey).Build();
        Assert.Equal(ResultStatus.Pass, EngineHarness.Eval(Rule(Community(CheckOperator.NotExists)), without).Status);

        Assert.Equal("1.1.0", EngineChanges.Released.Since("1.0.0", "1.1.0", Community(CheckOperator.Eq, "public"))?.Version);
        Assert.Null(EngineChanges.Released.Since("1.0.0", "1.1.0", Community(CheckOperator.NotExists) with { Key = @"HKLM\SOFTWARE\Policies\Beispiel" }));
    }

    [Fact]
    public void GPO_Baseline_uebernimmt_keine_geheimen_Werte()
    {
        using var temp = new TempFolder();
        File.WriteAllBytes(Path.Combine(temp.Path, "registry.pol"), Pol(
            (@"Software\Policies\Beispiel", "ApiToken", 1, Sz(Secret)),
            (PolicyKey, "1", 1, Sz(Secret)),
            (PolicyKey, "**del." + Secret, 1, Sz(" ")),
            (@"Software\Policies\Beispiel", "DisablePasswordSaving", 4, Dword(1))));
        File.WriteAllBytes(Path.Combine(temp.Path, "GptTmpl.inf"), Utf16Bom("[Registry Values]\nMACHINE\\" + ServiceKey + "\\" + Secret + "=4,4\n"
            + "MACHINE\\Software\\Beispiel\\Passphrase=1,\"" + Secret + "\"\nMACHINE\\System\\CurrentControlSet\\Control\\Lsa\\NoLMHash=4,1\n"));
        var baseline = Services.Baselines.Import(temp.Path, "Muster", ReadLimits.Default);
        Assert.DoesNotContain(Secret, RiegelJson.Serialize(baseline), StringComparison.Ordinal);
        Assert.Equal(["DisablePasswordSaving", "NoLMHash"], baseline.Rules.Select(r => ((RegistryCheck)r.Check!).Value).Order(StringComparer.Ordinal));
    }
}
