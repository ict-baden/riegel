// SPDX-License-Identifier: MIT
using System.Diagnostics;
using Riegel.Collector.Collection;
using Riegel.Core.Model;
using Riegel.Core.Services;
using Riegel.Platform.Windows;
using Riegel.Tests.Cli;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Windows.Collector;

/// <summary>
/// Der erhöhte Prozess schreibt und löscht in Ordnern unter dem Profil des Benutzers. Ersetzt ein Programm im selben Konto
/// sie nach dem Anlegen durch eine Verknüpfung, darf im Ziel nichts geschrieben oder gelöscht werden.
/// </summary>
public sealed class ReplacedFolderTests
{
    /// <summary>Verzeichnisverknüpfung (Junction, ohne besondere Rechte) statt des Ordners.</summary>
    private static void ReplaceByJunction(string folder, string target)
    {
        Directory.Delete(folder);
        var info = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{folder}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0, "mklink /J");
    }

    [Fact]
    public void Arbeitsordner_loescht_nichts_hinter_einer_Verknuepfung()
    {
        using var temp = new TempFolder();
        var target = temp.Sub("fremd");
        foreach (var name in new[] { "a.txt", "secedit.inf", "gpresult.xml" }) File.WriteAllText(Path.Combine(target, name), "x");
        var workspace = TempWorkspace.Create(200);
        Assert.NotNull(workspace);
        ReplaceByJunction(workspace.Path, target);
        try
        {
            workspace.Dispose();
            Assert.Equal(3, Directory.GetFiles(target).Length);
            Assert.False(workspace.Removed);
            Assert.True(Directory.Exists(workspace.Path));
        }
        finally { Directory.Delete(workspace.Path); } // nur die Verknüpfung
    }

    [Fact]
    public void Arbeitsordner_raeumt_seine_eigenen_Dateien_weg()
    {
        var workspace = TempWorkspace.Create(200);
        Assert.NotNull(workspace);
        foreach (var name in new[] { "secedit.inf", "secedit.log", "gpresult.xml" }) File.WriteAllText(workspace.File(name), "x");
        workspace.Dispose();
        Assert.True(workspace.Removed);
        Assert.False(Directory.Exists(workspace.Path));
    }

    /// <summary>Plattform mit dem echten Übergabeordner; <paramref name="during"/> läuft während der Erfassung.</summary>
    private sealed class HandoffPlatform(string root, Snapshot snapshot, Action during) : IPlatform
    {
        public bool CanCollect => true;
        public bool IsElevated => true;

        public Snapshot CollectThisMachine(CollectOptions o, CancellationToken ct)
        {
            during();
            return snapshot;
        }

        public string CreateHandoffDirectory(string token) => Handoff.CreateDirectory(root, token);
        public void CheckHandoffDirectory(string token) => Handoff.CheckDirectory(root, token);
        public HandoffResult RunElevatedCollect(string token, CancellationToken ct) => throw new NotSupportedException();
        public void OpenWithShell(string path) => throw new NotSupportedException();
        public string ExportCollectorBundle(string targetDir) => throw new NotSupportedException();
    }

    /// <summary>Auch nicht die Fehlerdatei: weder nach gelungener noch nach gescheiterter Erfassung.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Uebergabe_schreibt_nichts_hinter_eine_Verknuepfung(bool fails)
    {
        const string token = "0123456789abcdef-tausch"; // gitleaks:allow (fester Testwert des Übergabe-Kennzeichens)
        using var temp = new TempFolder();
        var (root, target) = (Path.Combine(temp.Path, "handoff"), temp.Sub("fremd"));
        var folder = Path.Combine(root, token);
        var platform = new HandoffPlatform(root, SnapshotBuilder.Windows11Workgroup("W11-TEST").Build(), () =>
        {
            ReplaceByJunction(folder, target);
            if (fails) throw new RiegelException(RglCodesCollector.CollectionFailed, "gescheitert");
        });
        var result = Cli.Cli.Run(Cli.Cli.With(platform: platform), "collect", "--handoff", token);
        try
        {
            Assert.Equal(3, result.Exit);
            Assert.Contains(fails ? RglCodesCollector.CollectionFailed : RglCodesCollector.HandoffReparsePoint, result.Err, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally { Directory.Delete(folder); } // nur die Verknüpfung
    }
}
