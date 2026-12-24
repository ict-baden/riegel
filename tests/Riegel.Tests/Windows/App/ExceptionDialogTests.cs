// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Session;
using Riegel.Tests.TestSupport;
using Riegel.ViewModels;
using static Riegel.Tests.Plants.WorkflowKit;

namespace Riegel.Tests.Windows.App;

/// <summary>Vorbelegung des Dialogs „Als bewusst offen begründen“ aus dem Ergebnis.</summary>
[Collection(AppCollection.Name)]
public sealed class ExceptionDialogTests
{
    /// <summary>
    /// Zu einem nicht gesetzten Wert schlug der Dialog „*“ vor: Die Ausnahme hätte danach jeden Wert gedeckt. Jetzt deckt sie
    /// genau „nicht gesetzt“; wird der Wert später gesetzt, ist der Befund wieder offen.
    /// </summary>
    [Theory]
    [InlineData(null, ValueSource.NotSet, "(not set)")]
    [InlineData(null, ValueSource.Unknown, "*")]
    [InlineData("0", ValueSource.LocalPolicy, "0")]
    public void Akzeptierter_Wert_aus_dem_Ergebnis(string? actual, ValueSource source, string expected) => Sta.Run(async () =>
    {
        await Task.Yield();
        using var plant = new TempPlant();
        var services = AppServices.From(Services());
        var context = PlantContext.Load(services, services.Plants.Open(plant.Folder, readOnly: false), isDemo: false);
        var result = Result("NET-08", ResultStatus.Fail, actual: actual) with { Source = source };
        var dialog = ExceptionDialogViewModel.ForResult(context, "HMI-TEST", result, context.Rule("NET-08"), "Titel");
        Assert.Equal(expected, dialog.AcceptedValue);
        Assert.Equal(expected == "*", dialog.Warnings.Any(w => w.StartsWith(RglCodesApp.AcceptedValueAny, StringComparison.Ordinal)));
        if (source != ValueSource.NotSet) return;

        // Die Auswertung versteht den Vorschlag: gesetzt gilt die Ausnahme nicht mehr
        ResultStatus Status(string? value) => services.Registers.Apply([result with { Actual = value }],
            Set([Exception("EX-0001", "NET-08", All, accepted: dialog.AcceptedValue).Approve()]), plant.Plant, "HMI-TEST", Today).Single().Status;
        Assert.Equal(ResultStatus.Exception, Status(null));
        Assert.Equal(ResultStatus.Fail, Status("0"));
    });
}
