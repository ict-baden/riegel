// SPDX-License-Identifier: MIT
using Riegel.Core.Baselines;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Settings;
using Riegel.Platform.Windows;
using Riegel.Session;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Windows.App;

/// <summary>Baselines in der Oberfläche: dieselbe Ablage und dieselbe Prüfung wie in der Befehlszeile.</summary>
[Collection(AppCollection.Name)]
public sealed class BaselineAppTests
{
    private static BaselineRule Rule(RegValueType type, System.Text.Json.JsonElement expected) => new("K1", "Vorgabe", null, null,
        new RegistryCheck(@"HKLM\SOFTWARE\Policies\Kunde", "W", type, null, CheckOperator.Eq, expected, WhenMissing.Fail, null, null, null), null, null);

    private static AppSession Session() => new(AppMode.Normal, PlatformFactory.Create(), RiegelSettings.Empty, RiegelSettings.Empty, saveSettings: false);

    [Fact]
    public void Nicht_auswertbare_Baseline_wird_nicht_gespeichert() => Sta.Run(async () =>
    {
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        string Source(string name, BaselineRule rule)
        {
            var path = Path.Combine(temp.Path, name);
            RiegelJson.WriteFile(path, new BaselineFile(SchemaIds.Baseline, "kunde", "Kunde", null, null, null, null, [rule]));
            return path;
        }
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        var e = await Assert.ThrowsAsync<RiegelException>(() => session.ImportBaselineAsync(Source("schlecht.json", Rule(RegValueType.Binary, JsonValues.Text("AQIDBAUG"))), "Kunde"));
        Assert.Equal(RglCodesEngine.OperatorMismatch, e.Code);
        Assert.False(Directory.Exists(plant.PathOf("baselines")));
        await session.ImportBaselineAsync(Source("gut.json", Rule(RegValueType.Dword, JsonValues.Number(1))), "Kunde");
        Assert.Equal("K1", session.Plant!.Baselines.Single().Rules.Single().Id);
        Assert.Equal("Kunde", PlantBaselines.List(plant.Plant).Single().Name);
    });

    /// <summary>Anlage, die Riegel 1.0.0 mit einer unbrauchbaren Baseline hinterlassen hat: öffnen und entfernen geht.</summary>
    [Fact]
    public void Beschaedigte_Anlage_oeffnet_sich_und_die_Baseline_laesst_sich_entfernen() => Sta.Run(async () =>
    {
        using var plant = new TempPlant();
        Directory.CreateDirectory(plant.PathOf("baselines"));
        RiegelJson.WriteFile(plant.PathOf("baselines/alt.json"), new BaselineFile(SchemaIds.Baseline, "alt", "Alt", null, null, null, null,
            [Rule(RegValueType.Binary, JsonValues.Text("AQIDBAUG"))]));
        using var session = Session();
        await session.OpenAsync(plant.Folder, readOnly: false);
        Assert.Equal("alt", session.Plant!.Baselines.Single().Id);
        await session.RemoveBaselineAsync("alt");
        Assert.Empty(session.Plant!.Baselines);
        Assert.Empty(Directory.GetFiles(plant.PathOf("baselines")));
    });
}
