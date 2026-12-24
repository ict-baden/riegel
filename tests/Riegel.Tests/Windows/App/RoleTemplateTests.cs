// SPDX-License-Identifier: MIT
using System.Globalization;
using Riegel.Core.Model;
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.Tests.TestSupport;
using Riegel.ViewModels;

namespace Riegel.Tests.Windows.App;

/// <summary>
/// Schaltflächen der Rollenvorlagen im Zuschnitt (Review docs-ui-7): sie zeigten in jeder Sprache den Dateinamen
/// („engineering-station“, „historian-server“, „hmi“, „jump-host“) statt des Rollennamens aus den Sprachdateien.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RoleTemplateTests
{
    [Theory]
    [InlineData("de", "hmi", "Bedienstation (HMI)")]
    [InlineData("de", "jump-host", "Sprungserver")]
    [InlineData("en", "historian-server", "Historian / server")]
    public void Schaltfläche_zeigt_den_Rollennamen_der_Oberflächensprache(string language, string key, string expected)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(language);
            var template = Assert.Single(RoleTemplate.Embedded(), t => t.Key == key);
            Assert.Equal(expected, template.Name);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void Jede_eingebettete_Vorlage_hat_eine_Rolle_und_keinen_Dateinamen_als_Titel()
    {
        var templates = RoleTemplate.Embedded().ToList();
        Assert.Equal(["engineering-station", "historian-server", "hmi", "jump-host"], templates.Select(t => t.Key));
        Assert.Empty(RoleTemplate.Unmapped());
        foreach (var language in new[] { "en", "de", "es", "fr", "zh-Hans" })
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = new CultureInfo(language);
                foreach (var t in RoleTemplate.Embedded())
                    Assert.False(t.Name == t.Key || t.Name.StartsWith('['), $"{language}: {t.Key} → {t.Name}");
            }
            finally { CultureInfo.CurrentUICulture = before; }
        }
    }

    /// <summary>
    /// Import über die Schaltfläche: für die Gruppen dieser Rolle; hat keine Gruppe die Rolle, erst nach Rückfrage für alle.
    /// </summary>
    [Fact]
    public void Import_gilt_fuer_die_Gruppen_der_Rolle_sonst_mit_Rueckfrage() => Sta.Run(async () =>
    {
        using var plant = new TempPlant(); // eine Gruppe: g-hmi
        using var session = new AppSession(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);
        await session.OpenAsync(plant.Folder, readOnly: false);
        var questions = new List<string>();
        bool answer = false;
        var dialogs = new TestDialogs { OnConfirm = (title, text) => { questions.Add(title + text); return answer; } };
        var page = new TailoringViewModel(session, dialogs);
        IReadOnlyList<TailoringEntry> Entries() => session.Plant!.Registers.Tailoring.Entries;
        RoleTemplate Template(string key) => page.RoleTemplates.Single(t => t.Key == key);

        await page.RoleTemplateCommand.ExecuteAsync(Template("hmi"));
        Assert.Empty(questions);
        Assert.Equal(3, Entries().Count);
        Assert.All(Entries(), t => Assert.True(!t.Scope.AllMachines && t.Scope.Groups.SequenceEqual(["g-hmi"])));

        await page.RoleTemplateCommand.ExecuteAsync(Template("jump-host"));
        Assert.Contains(Template("jump-host").Name, Assert.Single(questions), StringComparison.Ordinal);
        Assert.Equal(3, Entries().Count);
        answer = true;
        await page.RoleTemplateCommand.ExecuteAsync(Template("jump-host"));
        Assert.True(Entries().Count > 3);
        Assert.All(Entries().Skip(3), t => Assert.True(t.Scope.AllMachines));
    });
}
