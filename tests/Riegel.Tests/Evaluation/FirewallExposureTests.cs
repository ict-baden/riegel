// SPDX-License-Identifier: MIT
using System.Text.Json;
using Riegel.Core.Model;
using Riegel.Core.Services;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Evaluation;

/// <summary>
/// FW-11 auf echten Windows-Regelsätzen: Bis 1.0.0 galt jede Freigabe „alle Ports“ für irgendein Programm, einen Dienst oder
/// eine Store-App als offenes RDP, SMB und WinRM – 71, 79 und 143 Zeilen auf den drei Runnern, darunter genau zwei echte
/// Freigaben. Die einzelnen Fälle stehen als Vektoren an TNET-05 (RuleVectors/TestRules).
/// </summary>
public sealed class FirewallExposureTests
{
    private static readonly Lazy<RiegelServices> Services = new(() => RiegelServices.Create(new NullPlatform(), new FixedClock()));

    [Theory]
    [InlineData("windows-11-arm-admin")]
    [InlineData("windows-11-arm-nonadmin")]
    [InlineData("windows-2022-admin")]
    [InlineData("windows-2022-nonadmin")]
    [InlineData("windows-2025-admin")]
    [InlineData("windows-2025-nonadmin")]
    public void Aufgezeichnete_Rechner_nennen_nur_die_Regeln_die_RDP_und_WinRM_wirklich_oeffnen(string fixture)
    {
        var snapshot = Services.Value.Snapshots.Read(Path.Combine(RepoPaths.RecordedFixtures, fixture + ".snapshot.json"), ReadLimits.Default);
        var catalogue = Services.Value.Catalogue.LoadEmbedded();
        var result = Services.Value.Evaluator.Evaluate(snapshot, catalogue, EngineHarness.Context(new DateOnly(2026, 10, 19)))
            .Single(r => r.RuleId == "FW-11");
        Assert.Equal(ResultStatus.Fail, result.Status);
        Assert.Equal("""["tcp/3389","tcp/5986"]""", result.Actual);
        // Jede Regel einmal, mit dem Namen, den auch die Windows-Oberfläche zeigt (nicht „@FirewallAPI.dll,-28775“)
        Assert.Equal(2, result.Details!.Count);
        Assert.Contains(result.Details, d => d.Contains("Remote Desktop - User Mode (TCP-In)", StringComparison.Ordinal) && d.Contains("tcp/3389", StringComparison.Ordinal));
        Assert.Contains(result.Details, d => d.Contains("Windows Remote Management (HTTPS-In) (Azure)", StringComparison.Ordinal) && d.Contains("tcp/5986", StringComparison.Ordinal));
    }

    /// <summary>
    /// Kunden-Baselines prüfen auch andere Ports. Welches Programm dahinter lauscht, ist dort nicht bekannt: Eine Freigabe
    /// für alle Ports eines Programms zählt weiter.
    /// </summary>
    [Theory]
    [InlineData(4840, ResultStatus.Fail)]
    [InlineData(3389, ResultStatus.Pass)]
    public void Freigabe_aller_Ports_eines_Programms_zaehlt_nur_bei_Ports_mit_unbekanntem_Dienst(int port, ResultStatus expected)
    {
        var rule = RuleBuilder.Check("FW-11", "firewall").With(new FirewallExposureCheck([new PortSpec(NetProtocol.Tcp, port)], ProfileScope.All)).Build();
        var profile = new { enabled = true, defaultInbound = "block", defaultOutbound = "allow" };
        var opc = new { name = "Beispiel-OPC-Server", enabled = true, direction = "in", action = "allow", protocol = 6, localPorts = "*", remoteAddresses = "*", profiles = 7,
            application = @"C:\Program Files\Beispiel\opc.exe", service = (string?)null };
        var snapshot = SnapshotBuilder.Windows11Workgroup()
            .Api(ItemKeys.Firewall, new { currentProfiles = 2, profiles = new { domain = profile, @private = profile, @public = profile }, rulesCollected = true, rules = new[] { opc } })
            .Parsed(ItemKeys.ParsedFirewallRulesRegistry, Array.Empty<object>())
            .Build();
        var result = EngineHarness.Eval(rule, snapshot);
        Assert.Equal(expected, result.Status);
    }

    /// <summary>
    /// Regel einer Store-App: Nur die Registry nennt die Einschränkung, meist mit einem Namen „@…“, den erst das COM-Objekt
    /// auflöst. Sie zählt genau einmal, mit dem lesbaren Namen, wenn sie den Port nennt oder der Dienst dahinter unbekannt ist.
    /// </summary>
    [Theory]
    [InlineData("3389", 3389, ResultStatus.Fail)]
    [InlineData("*", 3389, ResultStatus.Pass)]
    [InlineData("*", 4840, ResultStatus.Fail)]
    [InlineData("4000-5000", 4840, ResultStatus.Fail)]
    public void Regel_einer_Store_App_mit_Ressourcennamen_geht_nicht_verloren(string localPorts, int port, ResultStatus expected)
    {
        var rule = RuleBuilder.Check("FW-11", "firewall").With(new FirewallExposureCheck([new PortSpec(NetProtocol.Tcp, port)], ProfileScope.All)).Build();
        var profile = new { enabled = true, defaultInbound = "block", defaultOutbound = "allow" };
        var com = new { name = "Beispiel-App", enabled = true, direction = "in", action = "allow", protocol = 6, localPorts, remoteAddresses = "*", profiles = 7,
            application = (string?)null, service = (string?)null };
        var registry = new { store = "local", name = "@{Beispiel?ms-resource://Beispiel/Name}", action = "Allow", active = true, dir = "In", protocol = "6",
            lports = new[] { localPorts }, scoped = true };
        var snapshot = SnapshotBuilder.Windows11Workgroup()
            .Api(ItemKeys.Firewall, new { currentProfiles = 2, profiles = new { domain = profile, @private = profile, @public = profile }, rulesCollected = true, rules = new[] { com } })
            .Parsed(ItemKeys.ParsedFirewallRulesRegistry, new[] { registry })
            .Build();
        var result = EngineHarness.Eval(rule, snapshot);
        Assert.Equal(expected, result.Status);
        // Eine Zeile je Profil, keine doppelte mit dem Ressourcennamen
        Assert.Equal(expected == ResultStatus.Fail ? 3 : 0, result.Details?.Count ?? 0);
        Assert.All(result.Details ?? [], d => Assert.Contains("Beispiel-App", d, StringComparison.Ordinal));
    }
}
