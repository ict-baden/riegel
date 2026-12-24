// SPDX-License-Identifier: MIT
using Riegel.Core.Diagnostics;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Infrastructure;

/// <summary>
/// Regressionstest (Review legal-6): das Protokoll unter %LocalAppData%\Riegel\logs enthält nie Pfade, Rechner-,
/// Benutzer- oder Domänennamen (docs/data-and-privacy.md). Vorher schrieb AppSession.Fail die Meldung einer
/// IOException unverändert – .NET setzt dort den vollen Pfad hinein.
/// </summary>
public sealed class LogPrivacyTests
{
    [Theory]
    [InlineData(@"Could not find file 'C:\Users\Musterperson\Documents\Riegel\exceptions.json'.", "Musterperson")]
    [InlineData(@"Access to the path 'D:\Riegel\Beispielkunde Werk\Linie3\exceptions.json' is denied.", "Beispielkunde")]
    [InlineData(@"Could not find a part of the path '\\fileserver\anlagen\Linie3\runs'.", "fileserver")]
    [InlineData("Could not find file '/home/musterperson/riegel/plant/riegel-plant.json'.", "musterperson")]
    [InlineData(@"The process cannot access the file D:\Anlagen\Linie3\measures.json because it is being used", "Linie3")]
    public void Pfade_aus_Ausnahmemeldungen_kommen_nicht_ins_Protokoll(string message, string secret)
    {
        var cleaned = Log.Clean(message);
        Assert.DoesNotContain(secret, cleaned, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ein Pfad reichte nur bis zum ersten Leerzeichen; Firmen- und Projektnamen dahinter blieben im Protokoll und im Diagnosepaket.</summary>
    [Theory]
    [InlineData(@"Executable: D:\Programme Musterfirma AG\Werk Sued\Riegel.exe", @"Executable: D:\…")]
    [InlineData(@"\\fileserver\Projekte Kunde Beispiel\Linie 3\x.json", @"\\SERVER-1\…")]
    [InlineData(@"'D:\Programme Musterfirma AG\x.json'", @"'D:\…'")]
    [InlineData(@"Nicht gefunden: \\?\UNC\fileserver\Kunde, Werk 2\x.json", @"Nicht gefunden: \\SERVER-1\…")]
    [InlineData(@"Nicht gefunden: \\?\D:\Kunde Beispiel\x.json: RGL-0002", @"Nicht gefunden: D:\…: RGL-0002")]
    [InlineData("//fileserver/Kunde Beispiel/Linie 3/x.json", "//SERVER-1/…")]
    [InlineData("D:/Kunde Beispiel/Linie 3/x.json", @"D:\…")]
    [InlineData("Datei \"D:\\L'Atelier Kunde\\Werk 1\\x.json\" gesperrt", "Datei \"D:\\…\" gesperrt")]
    [InlineData(@"\\fileserver\Werk 1 nach D:\Kunde Beispiel\x.json", @"\\SERVER-1\…")]
    [InlineData(@"\\fileserver\Werk 1, D:\Kunde Beispiel\x.json, S-1-5-32-544", @"\\SERVER-1\…, D:\…, S-1-5-32-544")]
    [InlineData(@"   at Riegel.X.Y() in C:\Bau Kunde\src\X.cs:line 42", @"   at Riegel.X.Y() in C:\…:line 42")]
    [InlineData("https://ict-baden.de/produkte/riegel/ und 11:15:22", "https://ict-baden.de/produkte/riegel/ und 11:15:22")]
    public void Pfade_mit_Leerzeichen_fallen_ganz_weg(string text, string expected) =>
        Assert.Equal(expected, new Anonymizer("PC-LABOR-01", "techniker", "WERK").Apply(text));

    [Fact]
    public void Hochkomma_im_Pfad_beendet_ihn_im_Protokoll_nicht() =>
        Assert.Equal("Could not find file '…'.", Log.Clean(@"Could not find file 'D:\L'Atelier Kunde\Werk Sued\x.json'."));

    [Fact]
    public void Rechner_und_Benutzername_werden_ersetzt()
    {
        var cleaned = Log.Clean($"Fehler auf {Environment.MachineName} für {Environment.UserName}");
        if (Environment.MachineName.Length >= 2) Assert.DoesNotContain(Environment.MachineName, cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Fehler auf ", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void Codes_und_Typen_bleiben_erhalten()
    {
        Assert.Equal("Fehler in der Oberfläche: System.InvalidOperationException: RGL-0415",
            Log.Clean("Fehler in der Oberfläche: System.InvalidOperationException: RGL-0415"));
        Assert.Equal("Import: 3 Datei(en)", Log.Clean("Import: 3 Datei(en)"));
    }

    [Fact]
    public void Log_Error_schreibt_die_bereinigte_Meldung()
    {
        using var temp = new TempFolder();
        var marker = "Prüfmarke-" + Guid.NewGuid().ToString("N")[..8];
        var previous = Log.Folder;
        try
        {
            Log.Start(temp.Path);
            Log.Error(marker, new IOException(@"Could not find file 'C:\Users\Musterperson\x.json'."));
        }
        finally
        {
            if (previous is null) Log.Stop(); else Log.Start(previous);
        }
        var text = string.Join("\n", Directory.GetFiles(temp.Path).Select(File.ReadAllText));
        var line = text.Split('\n').Single(l => l.Contains(marker, StringComparison.Ordinal));
        Assert.Contains("System.IO.IOException", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Musterperson", line, StringComparison.Ordinal);
    }
}
