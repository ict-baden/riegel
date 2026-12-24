// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;
using Riegel.Core.Services;
using Riegel.Core.Snapshots;
using Riegel.Tests.Parsing;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Parsing.ParsingSamples;

namespace Riegel.Tests.Snapshots;

/// <summary>Bordmittel-Pakete (spec 7.5): die Fixtures W7 und XP, Abdeckung genau für das Exportierte, Grenzen, Fehler.</summary>
public sealed class BuiltinBundleTests
{
    private const string Services = @"HKLM\SYSTEM\CurrentControlSet\Services";

    private static ISnapshotReader Reader() => RiegelServices.Create(new NullPlatform(), new FixedClock()).Snapshots;

    private static string Fixture(string name) => Path.Combine(RepoPaths.SyntheticFixtures, name);

    private static SnapshotItem Item(Snapshot s, string key) => s.Items.Single(i => ItemKeys.Same(i.Key, key));

    [Fact]
    public void Windows_7_Paket()
    {
        var s = Reader().FromBuiltinBundle(Fixture("PG-ALT-01_20261010.riegel-builtin"), ReadLimits.Default);
        Assert.Equal((SnapshotOrigin.Builtin, "PG-ALT-01", 7601, (int?)null, 1), (s.Origin, s.Machine.HostName, s.Machine.Build!.Value, s.Machine.Ubr, s.Machine.ProductType!.Value));
        // Bordmittel kennen keine DomainRole: null, nicht geraten
        Assert.Null(s.Machine.DomainRole);
        Assert.Equal(new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero), s.CollectedAtUtc);
        Assert.True(s.IsAdmin);
        LocalSchema.AssertValid(RiegelJson.Serialize(s), "PG-ALT-01");

        // Abdeckung genau für die exportierten Schlüssel
        var roots = s.Coverage.Select(c => c.Root).ToList();
        Assert.Contains(@"HKLM\SOFTWARE\Policies", roots);
        Assert.Contains(@"HKLM\SYSTEM\CurrentControlSet\Control\Lsa", roots);
        Assert.Contains(@"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", roots);
        Assert.DoesNotContain(@"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy", roots);
        Assert.DoesNotContain(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard", roots);
        Assert.Contains(s.Coverage, c => c.Root == Services && c.Recursive && c.MaxDepth == 1);

        var evidence = new RegistryEvidence(s);
        Assert.Equal(KeyEvidence.Present, evidence.Classify(@"HKLM\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", out _));
        // Im exportierten Teilbaum: nachweislich nicht vorhanden
        Assert.Equal(KeyEvidence.NotSet, evidence.Classify(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\PowerShell", out _));
        // Außerhalb: nicht erfasst
        Assert.Equal(KeyEvidence.Unavailable, evidence.Classify(@"HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard", out var dg));
        Assert.Equal(ItemStatus.NotCollected, dg!.Status);
        Assert.Equal(KeyEvidence.Unavailable, evidence.Classify(@"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile", out _));
        // Zwischenschlüssel, den die Datei auslässt, gibt es – seine Werte kennt das Paket nicht
        var windowsNt = Item(s, @"reg:HKLM\SOFTWARE\Policies\Microsoft\Windows NT").Value!.Value;
        Assert.Equal(0, windowsNt.GetProperty("valueFilter").GetArrayLength());
        Assert.Equal(["DNSClient"], windowsNt.GetProperty("subkeys").EnumerateArray().Select(e => e.GetString()));

        // Dienste: nur Start; ein nicht genannter Dienst ist nicht vorhanden
        var spooler = Item(s, @"reg:" + Services + @"\Spooler").Value!.Value;
        Assert.Equal(2, spooler.GetProperty("values").GetProperty("Start").GetProperty("v").GetInt32());
        Assert.Equal(["Start"], spooler.GetProperty("valueFilter").EnumerateArray().Select(e => e.GetString()));
        Assert.False(spooler.TryGetProperty("subkeys", out _));
        Assert.Equal(KeyEvidence.NotSet, evidence.Classify(Services + @"\TlntSvr", out _));
        // mrxsmb10 kommt vollständig aus der .reg-Datei
        Assert.False(Item(s, @"reg:" + Services + @"\mrxsmb10").Value!.Value.TryGetProperty("valueFilter", out _));
        // LanmanWorkstation steht nur über seinen exportierten Unterschlüssel im Paket: vorhanden, Werte nicht erfasst
        Assert.Equal(KeyEvidence.Present, evidence.Classify(Services + @"\LanmanWorkstation", out _));

        // Winlogon: nur die gefilterten Werte, kein Kennwort
        var winlogon = Item(s, @"reg:HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon").Value!.Value;
        Assert.Equal("0", winlogon.GetProperty("values").GetProperty("AutoAdminLogon").GetProperty("v").GetString());
        Assert.False(winlogon.GetProperty("values").TryGetProperty("DefaultPassword", out _));
        Assert.Contains("DefaultPassword", winlogon.GetProperty("valueFilter").EnumerateArray().Select(e => e.GetString()));

        // Sicherheitsvorlage, Überwachung, parsed:*
        Assert.Equal(ItemStatus.Ok, Item(s, ItemKeys.RawSeceditInf).Status);
        var secedit = Item(s, ItemKeys.ParsedSecedit);
        Assert.Equal("42", secedit.Value!.Value.GetProperty("sections").GetProperty("System Access").GetProperty("MaximumPasswordAge").GetString());
        var audit = Item(s, ItemKeys.AuditPolicy).Value!.Value;
        Assert.Equal(3, audit.GetProperty("{0CCE9215-69AE-11D9-BED3-505054503030}").GetInt32());
        Assert.Equal(7, audit.EnumerateObject().Count());

        // Alles andere aus dem Plan: nicht erfasst, mit Grund
        foreach (var key in new[] { ItemKeys.Firewall, ItemKeys.NetUserModals, ItemKeys.LsaRights, ItemKeys.RawRegistryPol, ItemKeys.RawGpresultXml,
                     @"wmi:root\cimv2:Win32_Service", @"wmi:root\Microsoft\Windows\Defender:MSFT_MpComputerStatus" })
        {
            var item = Item(s, key);
            Assert.Equal(ItemStatus.NotCollected, item.Status);
            Assert.StartsWith(RglCodesParsing.BundlePartMissing, item.Error, StringComparison.Ordinal);
        }
        Assert.Equal(ItemStatus.NotCollected, Item(s, ItemKeys.ParsedRegistryPol).Status);
        Assert.Equal(ItemStatus.NotCollected, Item(s, ItemKeys.ParsedFirewallRulesRegistry).Status);
    }

    [Fact]
    public void Windows_XP_Paket()
    {
        var s = Reader().FromBuiltinBundle(Fixture("XP-HMI-01_20261010.riegel-builtin"), ReadLimits.Default);
        Assert.Equal(("XP-HMI-01", 2600), (s.Machine.HostName, s.Machine.Build!.Value));
        LocalSchema.AssertValid(RiegelJson.Serialize(s), "XP-HMI-01");
        // XP hat kein auditpol /backup
        var audit = Item(s, ItemKeys.AuditPolicy);
        Assert.Equal(ItemStatus.NotCollected, audit.Status);
        Assert.Contains("auditpol.csv", audit.Error, StringComparison.Ordinal);
        // Tab-getrennte reg-query-Ausgabe (Form unverified) wird gelesen
        Assert.Equal(2, Item(s, @"reg:" + Services + @"\RemoteRegistry").Value!.Value.GetProperty("values").GetProperty("Start").GetProperty("v").GetInt32());
        // Automatische Anmeldung mit Kennwort: vorhanden, aber nur geschwärzt
        var values = Item(s, @"reg:HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon").Value!.Value.GetProperty("values");
        Assert.Equal("1", values.GetProperty("AutoAdminLogon").GetProperty("v").GetString());
        Assert.True(values.GetProperty("DefaultPassword").GetProperty("redacted").GetBoolean());
        Assert.False(values.GetProperty("DefaultPassword").TryGetProperty("v", out _));
    }

    [Fact]
    public void Gleiche_Eingabe_gleiches_Ergebnis()
    {
        var a = RiegelJson.Serialize(Reader().FromBuiltinBundle(Fixture("PG-ALT-01_20261010.riegel-builtin"), ReadLimits.Default));
        var b = RiegelJson.Serialize(Reader().FromBuiltinBundle(Fixture("PG-ALT-01_20261010.riegel-builtin"), ReadLimits.Default));
        Assert.Equal(a, b);
    }

    // ---------------------------------------------------------------- Fehler und feindliche Dateien

    private static TempFolder CopyBundle(out string folder)
    {
        var temp = new TempFolder();
        folder = BundleCopy.Create(temp, "HOST-T_20261012.riegel-builtin");
        return temp;
    }

    [Fact]
    public void Fehlgeschlagene_Schritte_werden_nicht_verwendet()
    {
        using var temp = CopyBundle(out var folder);
        File.WriteAllText(Path.Combine(folder, "exitcodes.txt"), "secedit=740\r\nauditpol=1\r\nreg-03=1\r\nservices=0\r\n");
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        var secedit = Item(s, ItemKeys.RawSeceditInf);
        Assert.Equal((ItemStatus.Error, 740), (secedit.Status, secedit.ErrorCode!.Value));
        Assert.StartsWith(RglCodesParsing.BundleStepFailed, secedit.Error, StringComparison.Ordinal);
        Assert.Equal(ItemStatus.Error, Item(s, ItemKeys.ParsedSecedit).Status);
        Assert.Equal(ItemStatus.Error, Item(s, ItemKeys.AuditPolicy).Status);
        Assert.False(s.IsAdmin);
        Assert.DoesNotContain(s.Coverage, c => c.Root.EndsWith(@"\Lsa", StringComparison.Ordinal));
        Assert.Equal(ItemStatus.NotCollected, Item(s, @"reg:HKLM\SYSTEM\CurrentControlSet\Control\Lsa").Status);
        // hostname.txt hat Vorrang vor dem Ordnernamen; das Datum kommt aus dem Ordnernamen
        Assert.Equal("PG-ALT-01", s.Machine.HostName);
        Assert.Equal(new DateTimeOffset(2026, 10, 12, 0, 0, 0, TimeSpan.Zero), s.CollectedAtUtc);
    }

    [Fact]
    public void Ohne_hostname_txt_kommt_der_Name_aus_dem_Ordner()
    {
        using var temp = CopyBundle(out var folder);
        File.Delete(Path.Combine(folder, "hostname.txt"));
        Assert.Equal("HOST-T", Reader().FromBuiltinBundle(folder, ReadLimits.Default).Machine.HostName);
    }

    [Theory]
    [InlineData("secedit.inf", RglCodesParsing.InvalidEncoding)]
    [InlineData("reg/03-lsa.reg", RglCodesParsing.InvalidEncoding)]
    [InlineData("auditpol.csv", RglCodesParsing.AuditCsvInvalid)]
    [InlineData("services-start.txt", RglCodesParsing.RegQueryInvalid)]
    public void Kaputte_Dateien_ergeben_RGL_Codes(string file, string code)
    {
        using var temp = CopyBundle(out var folder);
        var path = Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
        byte[] hostile = file switch
        {
            "secedit.inf" or "reg/03-lsa.reg" => [0xFF, 0xFE, 0x5B, 0x00, 0x00, 0xD8, 0x41, 0x00],
            "auditpol.csv" => Crlf("Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting,Setting Value\nX,System,Logon,{0CCE9215-69AE-11D9-BED3-505054503030},Success,,99\n"),
            _ => Crlf("HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Services\\X\n    kaputt\n"),
        };
        File.WriteAllBytes(path, hostile);
        var e = Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(folder, ReadLimits.Default));
        Assert.True(e.Code == code, e.ToString());
    }

    private const string SystemPolicies = @"reg:HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    /// <summary>Der Anmeldehinweis steht oft mehrzeilig in der Registry; reg export schreibt die Umbrüche roh in die Datei.</summary>
    [Fact]
    public void Mehrzeiliger_Registry_Text_gehoert_zum_Paket()
    {
        using var temp = CopyBundle(out var folder);
        BundleCopy.WriteReg(folder, "02-currentversion-policies.reg", BundleCopy.RegText(folder, "02-currentversion-policies.reg").TrimEnd()
            + "\r\n\"LegalNotice\"=\"Nur befugt.\r\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Fremd]\r\r\n; Zeile 3\"\r\n\"Danach\"=dword:00000001\r\n\r\n");
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        var values = Item(s, SystemPolicies).Value!.Value.GetProperty("values");
        Assert.Equal("Nur befugt.\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Fremd]\r\n; Zeile 3", values.GetProperty("LegalNotice").GetProperty("v").GetString());
        Assert.Equal(1, values.GetProperty("Danach").GetProperty("v").GetInt32());
        Assert.DoesNotContain(s.Items, i => i.Key.Contains("Fremd", StringComparison.Ordinal));
        Assert.Empty(BundleProblems.UnreadFiles(s));
    }

    [Fact]
    public void Kaputte_reg_Datei_kostet_nur_ihren_Bereich()
    {
        using var temp = CopyBundle(out var folder);
        const string root = @"HKLM\SYSTEM\CurrentControlSet\Control\Lsa";
        BundleCopy.WriteReg(folder, "03-lsa.reg", BundleCopy.RegText(folder, "03-lsa.reg").TrimEnd() + "\r\nkaputt\r\n");
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        var lsa = Item(s, "reg:" + root);
        Assert.Equal((ItemStatus.Error, false), (lsa.Status, lsa.Value.HasValue));
        Assert.Equal(RglCodesParsing.ItemError(RglCodesParsing.RegFileInvalid, "reg/03-lsa.reg", 11), lsa.Error);
        Assert.Equal([lsa.Error!], BundleProblems.UnreadFiles(s));
        // Auch die Werte vor der kaputten Zeile zählen nicht, und nichts darunter gilt als abgedeckt
        Assert.DoesNotContain(s.Items, i => i.Key.StartsWith("reg:" + root + @"\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(s.Coverage, c => c.Root.StartsWith(root, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(KeyEvidence.Unavailable, new RegistryEvidence(s).Classify(root + @"\MSV1_0", out _));
        // Der Rest ist da, und der Export geht unverändert durch den Leser (so liegt er in der Anlage)
        Assert.Equal(ItemStatus.Ok, Item(s, SystemPolicies).Status);
        var path = Path.Combine(temp.Path, "x.snapshot.json");
        File.WriteAllBytes(path, RiegelJson.SerializeToUtf8Bytes(s));
        LocalSchema.AssertValid(File.ReadAllText(path), "Paket mit kaputter Datei");
        Assert.Equal(RiegelJson.Serialize(s), RiegelJson.Serialize(Reader().Read(path, ReadLimits.Default)));
    }

    /// <summary>
    /// Ein nicht lesbarer Bereich ist unbekannt, nie „nicht gesetzt“: Gegenüber dem vollständigen Paket ändert sich ein
    /// Ergebnis nur zu „nicht prüfbar“. Die Datei steht in den Hinweisen, auch wenn services-start.txt den Dienst nennt.
    /// </summary>
    [Theory]
    [InlineData("01-policies.reg", true)]
    [InlineData("02-currentversion-policies.reg", true)]
    [InlineData("03-lsa.reg", true)]
    [InlineData("05-lanmanserver.reg", true)]
    [InlineData("08-firewallpolicy.reg", false)]
    [InlineData("09-terminalserver.reg", true)]
    [InlineData("11-usbstor.reg", true)]
    [InlineData("12-mrxsmb10.reg", false)]
    [InlineData("14-tcpip-parameters.reg", true)]
    public void Kaputte_reg_Datei_macht_Regeln_nur_nicht_pruefbar(string file, bool changes)
    {
        using var temp = CopyBundle(out var folder);
        var runs = RiegelServices.Create(new NullPlatform(), new FixedClock()).Runs;
        Dictionary<string, RuleResult> Results(Snapshot s) => runs.EvaluateOnly(s, new RunOptions(Language: "en")).Results.ToDictionary(r => r.RuleId);
        var whole = Results(Reader().FromBuiltinBundle(folder, ReadLimits.Default));
        BundleCopy.Break(folder, file);
        var read = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        Assert.StartsWith(RglCodesParsing.RegFileInvalid + ": reg/" + file + ":", Assert.Single(BundleProblems.UnreadFiles(read)), StringComparison.Ordinal);
        var broken = Results(read);
        Assert.Equal(whole.Keys.Order(), broken.Keys.Order());
        var changed = broken.Values.Where(r => r.Status != whole[r.RuleId].Status).ToList();
        Assert.All(changed, r => Assert.True(r.Status == ResultStatus.NotCheckable, $"{r.RuleId}: {whole[r.RuleId].Status} -> {r.Status}"));
        if (changes) Assert.NotEmpty(changed);
        Assert.Contains(broken.Values, r => r.Status is ResultStatus.Pass or ResultStatus.Fail);
    }

    /// <summary>
    /// Die Dienstliste deckt Services eine Ebene tief ab: Ein Dienst, der dort fehlt, gilt als nicht vorhanden – außer eine
    /// nicht lesbare Datei nennt ihn oder etwas darunter, dann gibt es ihn.
    /// </summary>
    [Theory]
    [InlineData("12-mrxsmb10.reg", "mrxsmb10", KeyEvidence.Unavailable)]
    [InlineData("06-lanmanworkstation.reg", "LanmanWorkstation", KeyEvidence.Present)]
    public void Kaputte_reg_Datei_belegt_ihren_Schluessel(string file, string service, object expected)
    {
        using var temp = CopyBundle(out var folder);
        var list = Path.Combine(folder, "services-start.txt");
        File.WriteAllText(list, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(list), @"(?im)^HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Services\\" + service + @"\r?\n.*\r?\n", ""));
        BundleCopy.Break(folder, file);
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        Assert.Equal((KeyEvidence)expected, new RegistryEvidence(s).Classify(Services + @"\" + service, out var item));
        Assert.True(item!.Status == ItemStatus.Error || item.Value!.Value.GetProperty("valueFilter").GetArrayLength() == 0);
    }

    /// <summary>
    /// USBSTOR und mrxsmb10 stehen zweimal im Paket: als .reg-Datei und mit ihrem Start-Wert in services-start.txt. Der Wert
    /// verdeckte die kaputte Datei; jetzt gilt der Schlüssel als nicht lesbar, wie bei jeder anderen Datei.
    /// </summary>
    [Theory]
    [InlineData("11-usbstor.reg", "USBSTOR")]
    [InlineData("12-mrxsmb10.reg", "mrxsmb10")]
    public void Start_Wert_aus_der_Dienstliste_verdeckt_keine_kaputte_reg_Datei(string file, string service)
    {
        using var temp = CopyBundle(out var folder);
        BundleCopy.Break(folder, file);
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        var item = Item(s, "reg:" + Services + @"\" + service);
        Assert.Equal((ItemStatus.Error, false), (item.Status, item.Value.HasValue));
        Assert.Equal([item.Error!], BundleProblems.UnreadFiles(s));
        // Die übrige Dienstliste zählt weiter
        Assert.Equal(ItemStatus.Ok, Item(s, "reg:" + Services + @"\Spooler").Status);
        Assert.Equal(KeyEvidence.NotSet, new RegistryEvidence(s).Classify(Services + @"\GibtEsNicht", out _));
    }

    /// <summary>Über alle Bereiche gesucht, dauerten schon 8.000 rund 30 s.</summary>
    [Fact]
    public void Sehr_viele_oberste_Schluessel_in_kurzer_Zeit()
    {
        using var temp = CopyBundle(out var folder);
        var text = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        for (int i = 0; i < 10_000; i++) text.Append(@"[HKEY_LOCAL_MACHINE\SOFTWARE\K").Append(i).Append(@"\A\B]").Append("\r\n\"V\"=dword:00000001\r\n");
        BundleCopy.WriteReg(folder, "20-viele.reg", text.ToString());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.True(s.Coverage.Count > 10_000);
    }

    /// <summary>Welcher Bereich fehlt, ist dann nicht zu sagen: lieber das ganze Paket ablehnen.</summary>
    [Fact]
    public void Kaputte_reg_Datei_ohne_Schluessel_ergibt_RGL_0263()
    {
        using var temp = CopyBundle(out var folder);
        BundleCopy.WriteReg(folder, "05-lanmanserver.reg", "Windows Registry Editor Version 5.00\r\n\r\nkaputt\r\n[HKEY_LOCAL_MACHINE\\SYSTEM\\A]\r\n");
        Assert.Equal(RglCodesParsing.RegFileInvalid, Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(folder, ReadLimits.Default)).Code);
    }

    [Fact]
    public void Jede_Datei_hat_eine_Groessengrenze()
    {
        using var temp = CopyBundle(out var folder);
        File.WriteAllBytes(Path.Combine(folder, "services-start.txt"), new byte[3000]);
        var e = Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(folder, ReadLimits.Default with { MaxTextFileBytes = 2048 }));
        Assert.Equal(RglCodesParsing.BundleFileTooLarge, e.Code);
    }

    [Fact]
    public void Geheimnisse_aus_reg_Exporten_werden_geschwaerzt()
    {
        using var temp = CopyBundle(out var folder);
        File.WriteAllBytes(Path.Combine(folder, "reg", "10-currentversion.reg"), Utf16Bom("""
            Windows Registry Editor Version 5.00

            [HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion]
            "CurrentBuild"="7601"

            [HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon]
            "AutoAdminLogon"="1"
            "DefaultPassword"="geheim-im-export"
            """));
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        Assert.DoesNotContain("geheim-im-export", RiegelJson.Serialize(s), StringComparison.Ordinal);
        // Der vollständige Export hat Vorrang vor winlogon.txt
        var winlogon = Item(s, @"reg:HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon").Value!.Value;
        Assert.False(winlogon.TryGetProperty("valueFilter", out _));
        Assert.True(winlogon.GetProperty("values").GetProperty("DefaultPassword").GetProperty("redacted").GetBoolean());
    }

    [Fact]
    public void Kein_Ordner_oder_kein_Hostname()
    {
        Assert.Equal(RglCodesCommon.NotFound, Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(Path.Combine(Path.GetTempPath(), "fehlt-" + Guid.NewGuid()), ReadLimits.Default)).Code);
        using var temp = new TempFolder();
        var empty = temp.Sub("leer");
        Assert.Equal(RglCodesParsing.BundleInvalid, Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(empty, ReadLimits.Default)).Code);
        File.WriteAllText(Path.Combine(empty, "hostname.txt"), "HOST\u0001\r\n", Encoding.ASCII);
        Assert.Equal(RglCodesParsing.BundleInvalid, Assert.Throws<RiegelException>(() => Reader().FromBuiltinBundle(empty, ReadLimits.Default)).Code);
    }

    [Fact]
    public void Ein_leeres_Paket_hat_keine_Abdeckung_und_alles_ist_nicht_erfasst()
    {
        using var temp = new TempFolder();
        var folder = temp.Sub("NUR-NAME_20261001.riegel-builtin");
        File.WriteAllText(Path.Combine(folder, "hostname.txt"), "NUR-NAME\r\n");
        var s = Reader().FromBuiltinBundle(folder, ReadLimits.Default);
        Assert.Empty(s.Coverage);
        Assert.False(s.IsAdmin);
        Assert.All(s.Items, i => Assert.Equal(ItemStatus.NotCollected, i.Status));
        Assert.All(s.Items.Where(i => i.Key.StartsWith("reg:", StringComparison.Ordinal)), i => Assert.Equal(JsonValueKind.Undefined, i.Value?.ValueKind ?? JsonValueKind.Undefined));
    }
}
