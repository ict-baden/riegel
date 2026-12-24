// SPDX-License-Identifier: MIT

namespace Riegel.Tests.Windows.App;

/// <summary>Angaben der App im Diagnosepaket: zum Programm nur Dateiname und Art des Orts, nie der Ordner.</summary>
public sealed class AppDiagnosticsTests
{
    public static TheoryData<string, string> Orte() => new()
    {
        { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Riegel", "Riegel.exe"), "Riegel.exe (Program Files)" },
        { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Kunde", "Riegel.exe"), "Riegel.exe (user profile)" },
        { @"D:\Programme Musterfirma AG\Werk Sued\Riegel.exe", "Riegel.exe (other folder)" },
        { @"\\server\Musterfirma\Riegel.exe", "Riegel.exe (other folder)" },
    };

    [Theory]
    [MemberData(nameof(Orte))]
    public void Programm_ohne_Ordner(string exe, string expected) => Assert.Equal(expected, AppDiagnostics.Location(exe));

    [Fact]
    public void Angaben_enthalten_den_Ordner_des_Programms_nicht()
    {
        var executable = Assert.Single(AppDiagnostics.Info(null), p => p.Key == "Executable").Value;
        Assert.DoesNotContain(Path.DirectorySeparatorChar, executable);
        Assert.EndsWith(")", executable, StringComparison.Ordinal);
    }
}
