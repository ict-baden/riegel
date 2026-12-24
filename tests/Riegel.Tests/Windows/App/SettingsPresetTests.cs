// SPDX-License-Identifier: MIT
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.ViewModels;

namespace Riegel.Tests.Windows.App;

/// <summary>
/// Einstellungsseite mit Vorgaben aus defaults.json: Eine Änderung an einer Einstellung schreibt die übrigen vorgegebenen
/// Werte nicht ins Benutzerprofil. Design und Berichtssprache standen danach fest, und spätere Vorgaben wirkten nicht mehr.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SettingsPresetTests
{
    private static readonly RiegelSettings Machine = new(Theme: "dark", DefaultPlantFolder: @"D:\Anlagen", StaleDays: 14, ReportLanguage: "en");

    private static void With(RiegelSettings user, Action<AppSession, SettingsViewModel> test) => Sta.Run(async () =>
    {
        await Task.Yield();
        using var session = new AppSession(AppMode.Normal, PlatformFactory.Create(), user, Machine, saveSettings: false);
        test(session, new SettingsViewModel(session, new TestDialogs()));
    });

    [Fact]
    public void Unveraenderte_Vorgaben_bleiben_Vorgaben() => With(RiegelSettings.Empty, (session, vm) =>
    {
        vm.WarnDays = "20";
        Assert.Equal(new RiegelSettings(WarnDays: 20), session.UserSettings);
        foreach (var name in new[] { "theme", "reportLanguage", "staleDays", "defaultPlantFolder" }) Assert.True(session.Settings.IsPreset(name), name);
        Assert.NotNull(vm.ReportLanguagePreset);
        Assert.NotNull(vm.ThemePreset);
    });

    [Fact]
    public void Eigene_Wahl_wird_gespeichert() => With(RiegelSettings.Empty, (session, vm) =>
    {
        vm.ReportLanguage = vm.ReportLanguages.Single(l => l.Value == "de");
        Assert.Equal(new RiegelSettings(ReportLanguage: "de"), session.UserSettings);
        Assert.False(session.Settings.IsPreset("reportLanguage"));
        Assert.True(session.Settings.IsPreset("theme"));
    });

    /// <summary>Wer denselben Wert wie die Vorgabe ausdrücklich gespeichert hat, behält ihn.</summary>
    [Fact]
    public void Gespeicherte_Wahl_bleibt() => With(new RiegelSettings(Theme: "dark", ReportLanguage: "en"), (session, vm) =>
    {
        vm.WarnDays = "20";
        Assert.Equal(new RiegelSettings(Theme: "dark", WarnDays: 20, ReportLanguage: "en"), session.UserSettings);
    });
}
