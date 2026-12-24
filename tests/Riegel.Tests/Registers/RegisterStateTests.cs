// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Core.Model.Reports;
using Riegel.Tests.Plants;
using Riegel.Tests.TestSupport;
using static Riegel.Tests.Plants.WorkflowKit;
using CliRunner = Riegel.Tests.Cli.Cli;

namespace Riegel.Tests.Registers;

/// <summary>
/// Ein Eintrag hat überall denselben Zustand: Liste der Befehlszeile, Oberfläche (<c>RegisterRulesTests</c>), Prüfung und
/// Auswertung. Listen und Oberfläche rechneten ihn selbst aus und zeigten „gültig“, während die Auswertung die Ausnahme
/// als beantragt behandelte.
/// </summary>
public sealed class RegisterStateTests
{
    public static TheoryData<string, RegisterEntryState> Cases => new()
    {
        { "ohne Freigabe", RegisterEntryState.Pending },
        { "ohne Inhalts-Hash", RegisterEntryState.Pending },
        { "Freigabe in der Zukunft", RegisterEntryState.Pending },
        { "nach Freigabe geändert", RegisterEntryState.ChangedAfterApproval },
        { "abgelaufen", RegisterEntryState.Expired },
        { "läuft bald ab", RegisterEntryState.Expiring },
        { "gültig", RegisterEntryState.Valid },
    };

    /// <summary>Ausnahme und Zuschnitt zu einem Fall aus <see cref="Cases"/>, für alle Rechner und Tag 2026-10-18.</summary>
    internal static (ExceptionEntry Exception, TailoringEntry Tailoring) Entries(string name)
    {
        var (on, review) = name switch
        {
            "Freigabe in der Zukunft" => (Today.AddDays(30), Today.AddMonths(6)),
            "abgelaufen" => (Today.AddMonths(-13), Today.AddDays(-1)),
            "läuft bald ab" => (Today.AddMonths(-11), Today.AddDays(10)),
            _ => (Today.AddMonths(-1), Today.AddMonths(6)),
        };
        var e = Exception("EX-0001", "NET-08", All);
        var t = Tailoring("TL-0001", "NET-01", All);
        if (name == "ohne Freigabe") return (e, t);
        (e, t) = (e.Approve(on, review), t.Approve(on, review));
        return name switch
        {
            "ohne Inhalts-Hash" => (e with { Approval = e.Approval with { ApprovedContentSha256 = null } }, t with { Approval = t.Approval with { ApprovedContentSha256 = null } }),
            "nach Freigabe geändert" => (e with { Justification = e.Justification + " Ergänzt." }, t with { Reason = t.Reason + " Ergänzt." }),
            _ => (e, t),
        };
    }

    private static string Key(RegisterEntryState state) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(state.ToString());

    [Theory]
    [MemberData(nameof(Cases))]
    public void Liste_und_Auswertung_nennen_denselben_Zustand(string name, RegisterEntryState expected)
    {
        using var plant = new TempPlant();
        var (exception, tailoring) = Entries(name);
        var registers = Set([exception], [tailoring]);
        plant.WriteRegisters(registers);

        foreach (var register in new[] { "exceptions", "tailoring" })
        {
            var list = CliRunner.Run(register, "list", "--plant", plant.Folder, "--format", "json");
            Assert.True(list.Exit == 0, list.ToString());
            Assert.Equal(Key(expected), list.Json().GetProperty("entries").EnumerateArray().Single().GetProperty("state").GetString());
        }
        var expiring = CliRunner.Run("exceptions", "expiring", "--plant", plant.Folder, "--format", "json").Json().GetProperty("entries").GetArrayLength();
        Assert.Equal(expected is RegisterEntryState.Expiring or RegisterEntryState.Expired ? 1 : 0, expiring);

        var results = Services().Registers.Apply([Result("NET-01", ResultStatus.Fail), Result("NET-08", ResultStatus.Fail)], registers, plant.Plant, "HMI-TEST", Today);
        bool inForce = expected is RegisterEntryState.Valid or RegisterEntryState.Expiring;
        Assert.Equal(inForce ? ResultStatus.OutOfScope : ResultStatus.Fail, results[0].Status);
        Assert.Equal(inForce ? ResultStatus.Exception : ResultStatus.Fail, results[1].Status);
        Assert.Equal(expected switch
        {
            RegisterEntryState.Valid => ResultFlags.None,
            RegisterEntryState.Expiring => ResultFlags.ExceptionExpiring,
            RegisterEntryState.Expired => ResultFlags.ExceptionExpired,
            RegisterEntryState.ChangedAfterApproval => ResultFlags.ExceptionPending | ResultFlags.ExceptionChangedAfterApproval,
            _ => ResultFlags.ExceptionPending,
        }, results[1].Flags);
    }

    /// <summary><c>expiring --days</c> ändert nur die Frist, nicht die übrigen Regeln.</summary>
    [Fact]
    public void Frist_der_Liste_laesst_sich_angeben()
    {
        using var plant = new TempPlant();
        plant.WriteRegisters(Set([Exception("EX-0001", "NET-08", All).Approve(Today.AddMonths(-6), Today.AddDays(45))]));
        int Count(params string[] days) => CliRunner.Run(["exceptions", "expiring", "--plant", plant.Folder, "--format", "json", .. days]).Json().GetProperty("entries").GetArrayLength();
        Assert.Equal(0, Count());
        Assert.Equal(1, Count("--days", "45"));
        Assert.Equal(0, Count("--days", "44"));
    }
}
