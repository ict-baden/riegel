// SPDX-License-Identifier: MIT
using Riegel.Core.Parsing;
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Windows.App;

/// <summary>Import eines Bordmittel-Pakets mit nicht lesbarer .reg-Datei: die Oberfläche warnt und nennt Rechner und Datei.</summary>
[Collection(AppCollection.Name)]
public sealed class BundleImportAppTests
{
    [Fact]
    public void Import_warnt_vor_einem_nicht_lesbaren_Teil() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var bundle = BundleCopy.Create(temp);
        using var session = new AppSession(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (k, t) => notices.Add((k, t));
        await session.OpenAsync(plant.Folder, readOnly: false);
        BundleCopy.Break(bundle, "03-lsa.reg");
        await session.ImportAsync([bundle], null, null, writeRecord: false);
        Assert.Equal(NoticeKind.Warning, notices[^1].Kind);
        Assert.Contains("PG-ALT-01 (" + RglCodesParsing.RegFileInvalid + ": reg/03-lsa.reg", notices[^1].Text, StringComparison.Ordinal);
        Assert.NotNull(session.Plant!.Machine("PG-ALT-01")!.Latest);
    });

    [Fact]
    public void Vollstaendiges_Paket_ohne_Warnung() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        using var session = new AppSession(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);
        var notices = new List<(NoticeKind Kind, string Text)>();
        session.Notice += (k, t) => notices.Add((k, t));
        await session.OpenAsync(plant.Folder, readOnly: false);
        await session.ImportAsync([BundleCopy.Create(temp)], null, null, writeRecord: false);
        Assert.Equal(NoticeKind.Success, notices[^1].Kind);
    });
}
