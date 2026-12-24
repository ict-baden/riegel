// SPDX-License-Identifier: MIT
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;
using Riegel.Core.Services;
using Riegel.Core.Snapshots;
using Riegel.Tests.Parsing;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Cli;

/// <summary>Stellt die Ablage von Riegel 1.0.0 nach: Export Byte für Byte wie auf dem Datenträger, der Lauf trägt dessen SHA-256.</summary>
internal static class OldStorage
{
    /// <summary>Ersetzt die geschwärzte Ablage von <paramref name="export"/> durch die alte; gibt deren Pfad zurück.</summary>
    public static string Restore(string plant, string export)
    {
        var sha = Hashes.Sha256File(export);
        var (runFile, run) = Directory.GetFiles(Path.Combine(plant, "runs"), "*.results.json", SearchOption.AllDirectories)
            .Select(f => (f, RiegelJson.ReadFile<Run>(f, 1 << 24)))
            .Single(x => x.Item2.CollectedAtUtc == RiegelServices.CreateDefault(new NullPlatform()).Snapshots.Read(export, ReadLimits.Default).CollectedAtUtc);
        Assert.NotEqual(sha, run.Snapshot.Sha256);
        var stored = Path.Combine(plant, run.Snapshot.Path.Replace('/', Path.DirectorySeparatorChar));
        Delete(stored);
        var target = Path.Combine(Path.GetDirectoryName(stored)!, Path.GetFileName(export));
        File.Copy(export, target);
        File.Copy(export + ".sha256", target + ".sha256");
        var id = RunIds.Create(run.EvaluatedAtUtc, sha, run.Catalogue.Sha256, run.Registers);
        foreach (var file in Directory.GetFiles(Path.Combine(plant, "imports")).Append(runFile))
            File.WriteAllText(file, File.ReadAllText(file).Replace(run.Id, id, StringComparison.Ordinal).Replace(run.Snapshot.Sha256, sha, StringComparison.Ordinal)
                .Replace(Path.GetFileName(stored), Path.GetFileName(export), StringComparison.Ordinal));
        File.Move(runFile, runFile.Replace(run.Id, id, StringComparison.Ordinal));
        return target;
    }

    public static void Delete(string export)
    {
        File.Delete(export);
        File.Delete(export + ".sha256");
    }
}

/// <summary>
/// Rohdaten mit Geheimnissen (secedit, gpresult, Registry.pol): Der Sammler schreibt sie unverändert auf den Datenträger.
/// Anlagenordner und Nachweispaket enthielten sie genauso, obwohl der Leser beim Auswerten schwärzte. Jetzt liegt dort die
/// geschwärzte Fassung; Exporte, die eine ältere Version ungeschwärzt abgelegt hat, bleiben, bis neu ausgewertet wird.
/// </summary>
public sealed class StoredSecretsTests
{
    private const string Host = "HMI-TEST";
    private static readonly string[] Secrets = ["geheim-inf", "geheim-token", "geheim-gpp", "geheim-snmp"];

    /// <summary>Export mit Geheimnissen in allen drei Rohdaten und in einem Registry-Eintrag.</summary>
    internal static SnapshotBuilder WithSecrets(DateTimeOffset collected)
    {
        var pol = ParsingSamples.Pol((@"Software\Policies\Beispiel", "ApiToken", 1, ParsingSamples.Sz("geheim-token")));
        return SnapshotBuilder.Windows10Ltsc2019(Host).Origin(SnapshotOrigin.Collector).CollectedAt(collected)
            .RegistryValue(@"HKLM\SOFTWARE\Policies\SNMP\Parameters\ValidCommunities", "1", RegValueType.Sz, "geheim-snmp")
            .Api(ItemKeys.RawSeceditInf, new { text = "[System Access]\r\nMinimumPasswordLength = 8\r\n[Registry Values]\r\nMACHINE\\Software\\Beispiel\\Passphrase=1,\"geheim-inf\"\r\n" })
            .Api(ItemKeys.RawRegistryPol, new { base64 = Convert.ToBase64String(pol), sha256 = Hashes.Sha256Hex(pol) })
            .Api(ItemKeys.RawGpresultXml, new { text = GpresultAndFirewallTests.Sample().Replace(">geheim<", ">geheim-gpp<", StringComparison.Ordinal) });
    }

    private sealed class Rig : IDisposable
    {
        private readonly UiCulture _culture = new("en");
        private int _count;

        public Rig()
        {
            Plant = Path.Combine(Temp.Path, "anlage");
            Ok("plant", "init", Plant, "--name", "Linie 3");
        }

        public TempFolder Temp { get; } = new();
        public string Plant { get; }

        public string Export(int day = 16, bool gzip = false) =>
            WithSecrets(new(2026, 10, day, 8, 0, 0, TimeSpan.Zero)).WriteTo(Temp.Sub("export" + _count++), gzip);

        public CliResult Ok(params string[] args)
        {
            var result = Cli.Run(args);
            Assert.True(result.Exit == 0, result.ToString());
            return result;
        }

        public CliResult Import(string export, params string[] options)
        {
            var result = Cli.Run(["import", export, "--plant", Plant, .. options]);
            Assert.True(result.Exit is 0 or 1 or 2, result.ToString());
            return result;
        }

        public (CliResult Result, string Zip) Evidence(params string[] options)
        {
            var folder = Path.Combine(Temp.Path, "paket" + _count++);
            var result = Ok(["report", "--plant", Plant, "--format", "csv", "--evidence", "--out", folder, .. options]);
            return (result, Assert.Single(Directory.GetFiles(folder, "*.zip")));
        }

        public string[] Stored => [.. Directory.GetFiles(Path.Combine(Plant, "snapshots", Host)).Where(f => !f.EndsWith(".sha256", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

        public List<Run> Runs => [.. Directory.GetFiles(Path.Combine(Plant, "runs", Host)).Select(f => RiegelJson.ReadFile<Run>(f, 1 << 24))
            .OrderBy(r => r.CollectedAtUtc).ThenBy(r => r.EvaluatedAtUtc)];

        public string AsStoredBy100(string export) => OldStorage.Restore(Plant, export);

        public void Dispose()
        {
            Temp.Dispose();
            _culture.Dispose();
        }
    }

    /// <summary>Kein Geheimnis im Text und in keiner base64-Zeichenkette darin (Registry.pol ist UTF-16).</summary>
    private static void AssertClean(string name, byte[] content)
    {
        var text = Encoding.UTF8.GetString(content);
        foreach (var secret in Secrets) Assert.False(text.Contains(secret, StringComparison.Ordinal), $"{name}: {secret}");
        if (!name.EndsWith(".json", StringComparison.Ordinal)) return;
        Walk(JsonNode.Parse(text));

        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (_, child) in o) Walk(child);
                    break;
                case JsonArray a:
                    foreach (var child in a) Walk(child);
                    break;
                case JsonValue v when v.TryGetValue<string>(out var s) && s.Length > 8:
                    var buffer = new byte[s.Length];
                    if (!Convert.TryFromBase64String(s, buffer, out int n)) return;
                    var decoded = Encoding.Unicode.GetString(buffer, 0, n);
                    foreach (var secret in Secrets) Assert.False(decoded.Contains(secret, StringComparison.Ordinal), $"{name} (base64): {secret}");
                    break;
            }
        }
    }

    private static void AssertCleanZip(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("snapshots/", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("imports/", StringComparison.Ordinal));
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            AssertClean(entry.FullName, buffer.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ablage_und_Nachweispaket_enthalten_keine_Geheimnisse(bool gzip)
    {
        using var rig = new Rig();
        rig.Import(rig.Export(day: 15, gzip));
        var export = rig.Export(gzip: gzip);
        rig.Import(export);
        foreach (var file in Directory.GetFiles(rig.Plant, "*", SearchOption.AllDirectories)) AssertClean(file, File.ReadAllBytes(file));
        Assert.Equal(["HMI-TEST_20261015T080000Z.snapshot.json", "HMI-TEST_20261016T080000Z.snapshot.json"], rig.Stored.Select(Path.GetFileName));

        // Der Importnachweis nennt die Datei, die auf dem Datenträger lag; Begleitdatei und Lauf nennen die Ablage
        var record = RiegelJson.ReadFile<ImportRecord>(Directory.GetFiles(Path.Combine(rig.Plant, "imports")).Single(f => File.ReadAllText(f).Contains("20261016", StringComparison.Ordinal)), 1 << 20);
        Assert.Equal(Hashes.Sha256File(export), Assert.Single(record.Files).Sha256);
        Assert.Equal(HashCheckStatus.Ok, SnapshotFile.Verify(rig.Stored[1]).Status);
        Assert.Equal(Hashes.Sha256File(rig.Stored[1]), rig.Runs[^1].Snapshot.Sha256);

        var (result, zip) = rig.Evidence();
        Assert.Equal("", result.Err);
        AssertCleanZip(zip);
        rig.Ok("verify", zip);
    }

    [Fact]
    public void Export_ohne_Geheimnisse_bleibt_Byte_fuer_Byte()
    {
        using var rig = new Rig();
        var export = SnapshotBuilder.Windows10Ltsc2019(Host).WriteTo(rig.Temp.Sub("export"), gzip: true);
        rig.Import(export);
        Assert.Equal(File.ReadAllBytes(export), File.ReadAllBytes(Assert.Single(rig.Stored)));
    }

    /// <summary>Wiederkehrender Import eines Ordners: weder mit der neuen noch mit einer alten Ablage ein Konflikt (RGL-0405) oder ein neuer Lauf.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Zweiter_Import_wird_uebersprungen(bool gzip, bool old)
    {
        using var rig = new Rig();
        var export = rig.Export(gzip: gzip);
        rig.Import(export);
        if (old) rig.AsStoredBy100(export);
        var before = rig.Stored.Select(f => (f, Hashes.Sha256File(f))).ToList();
        var again = rig.Import(export);
        Assert.Equal(0, again.Exit);
        Assert.Contains("already", again.Out, StringComparison.Ordinal);
        Assert.Single(rig.Runs);
        Assert.Equal(before, rig.Stored.Select(f => (f, Hashes.Sha256File(f))));
    }

    [Fact]
    public void Anderer_Export_mit_demselben_Namen_bleibt_ein_Konflikt()
    {
        using var rig = new Rig();
        rig.Import(rig.Export());
        var other = WithSecrets(new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero)).NonAdmin().WriteTo(rig.Temp.Sub("anderer"));
        var result = Cli.Run("import", other, "--plant", rig.Plant);
        Assert.Equal(3, result.Exit);
        Assert.Contains("RGL-0405", result.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ungeschwärzt abgelegt von Riegel 1.0.0: Das Paket warnt; <c>--reevaluate</c> legt die geschwärzte Fassung daneben. Die alte Datei bleibt,
    /// weil der alte Lauf an ihrem SHA-256 hängt, und der neue Lauf ist eine erneute Auswertung, kein neuer Stand.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Alte_Ablage_warnt_und_wird_mit_reevaluate_ersetzt(bool gzip)
    {
        using var rig = new Rig();
        rig.Import(rig.Export(day: 10));
        OldStorage.Delete(Assert.Single(rig.Stored)); // nur der Lauf davor zählt
        var export = rig.Export(gzip: gzip);
        rig.Import(export);
        var raw = rig.AsStoredBy100(export);
        var sha = Hashes.Sha256File(raw);
        var earlier = rig.Runs.Single(r => r.CollectedAtUtc.Day == 10);
        var first = rig.Runs.Single(r => r.CollectedAtUtc.Day == 16);

        var (warned, packed) = rig.Evidence();
        Assert.Contains("still contains secrets in clear text", warned.Err, StringComparison.Ordinal);
        Assert.Contains(Host, warned.Err, StringComparison.Ordinal);
        Assert.Contains("--reevaluate", warned.Err, StringComparison.Ordinal);
        rig.Ok("verify", packed);

        var (done, zip) = rig.Evidence("--reevaluate");
        Assert.Equal("1 machine evaluated again: HMI-TEST", done.Err.Trim());
        AssertCleanZip(zip);
        rig.Ok("verify", zip);
        Assert.Equal(sha, Hashes.Sha256File(raw));
        var copy = rig.Stored.Single(f => f != raw);
        AssertClean(copy, File.ReadAllBytes(copy));
        var latest = rig.Runs[^1];
        Assert.Equal((first.Id, earlier.Id, Hashes.Sha256File(copy)), (latest.ReEvaluationOf, latest.PreviousRunId, latest.Snapshot.Sha256));

        // Danach ist nichts mehr zu tun, auch nicht für den Ordner des Rechners, in dem jetzt beide Fassungen liegen
        Assert.Equal("", rig.Evidence("--reevaluate").Result.Err);
        int runs = rig.Runs.Count;
        Assert.Contains("already", rig.Import(Path.Combine(rig.Plant, "snapshots", Host)).Out, StringComparison.Ordinal);
        Assert.Equal((runs, 2), (rig.Runs.Count, rig.Stored.Length));
        Assert.Equal(1, rig.Import(Path.Combine(rig.Plant, "snapshots", Host), "--reevaluate", "--format", "json").Json().GetProperty("machines").GetArrayLength());
        Assert.Equal(2, rig.Stored.Length);
    }

    [Theory]
    [InlineData("MinimumPasswordLength", "\\ud800")]
    [InlineData("\"key\": \"raw:secedit-inf\"", "\"key\": \"fremd\"")]
    [InlineData("\"items\": [", "\"items\": [ null,")]
    public void Beschaedigter_Export_ist_ein_RGL_Fehler(string from, string to)
    {
        var json = WithSecrets(new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero)).ToJson();
        Assert.Contains(from, json, StringComparison.Ordinal);
        var e = Assert.Throws<RiegelException>(() => SnapshotRedaction.Redacted(Encoding.UTF8.GetBytes(json.Replace(from, to, StringComparison.Ordinal)), "x.snapshot.json", ReadLimits.Default));
        Assert.Equal(RglCodesParsing.SnapshotInvalid, e.Code);
    }

    /// <summary>Rohdaten, die sich nicht lesen lassen, können Geheimnisse enthalten: nicht ablegen. Die Ablage hängt nicht von der Sprache ab.</summary>
    [Fact]
    public void Unlesbare_Rohdaten_werden_nicht_abgelegt()
    {
        using var rig = new Rig();
        var export = WithSecrets(new(2026, 10, 16, 8, 0, 0, TimeSpan.Zero)).Api(ItemKeys.RawGpresultXml, new { text = "<Rsop>geheim-gpp" }).WriteTo(rig.Temp.Sub("export"));
        rig.Import(export);
        var stored = Assert.Single(rig.Stored);
        AssertClean(stored, File.ReadAllBytes(stored));
        var sha = Hashes.Sha256File(stored);
        OldStorage.Delete(stored);
        using (new UiCulture("de")) rig.Import(export);
        Assert.Equal(sha, Hashes.Sha256File(Assert.Single(rig.Stored)));
        rig.Ok("verify", rig.Evidence().Zip);
    }
}
