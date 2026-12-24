// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Core.Parsing;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Cli;

/// <summary>
/// Bordmittel-Pakete mit mehrzeiligem Registry-Text oder einer nicht lesbaren .reg-Datei: check und import werten aus, was
/// lesbar ist, und nennen auf stderr die Datei, deren Bereich fehlt (vorher RGL-0263 für das ganze Paket).
/// </summary>
public sealed class BundleProblemTests
{
    [Fact]
    public void Paket_mit_mehrzeiligem_Anmeldehinweis_wird_ausgewertet()
    {
        using var temp = new TempFolder();
        var bundle = BundleCopy.Create(temp);
        const string file = "02-currentversion-policies.reg";
        BundleCopy.WriteReg(bundle, file, BundleCopy.RegText(bundle, file).TrimEnd() + "\r\n\"LegalNotice\"=\"Nur befugt.\r\r\nZweite Zeile\"\r\n\r\n");
        var result = Cli.Run("check", "--snapshot", bundle, "--brief");
        Assert.True(result.Exit is 0 or 1 or 2, result.ToString());
        Assert.DoesNotContain("RGL-", result.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("03-lsa.reg", "CRED-13")]       // RestrictAnonymous
    [InlineData("11-usbstor.reg", "MED-05")]    // Start, steht auch in services-start.txt
    [InlineData("12-mrxsmb10.reg", "NET-02")]   // ebenso
    public void Nicht_lesbare_reg_Datei_wird_genannt_und_der_Rest_ausgewertet(string file, string ruleId)
    {
        using var _ = new UiCulture("en");
        using var temp = new TempFolder();
        using var plant = new TempPlant();
        var bundle = BundleCopy.Create(temp);
        BundleCopy.Break(bundle, file);
        var expected = "Warning: a part of the bundle " + Path.GetFileName(bundle) + " cannot be read and is not evaluated – "
            + RglCodesParsing.RegFileInvalid + ": reg/" + file + ": line ";
        foreach (var result in new[] { Cli.Run("check", "--snapshot", bundle, "--format", "json"), Cli.Run("import", bundle, "--plant", plant.Folder, "--format", "json") })
        {
            Assert.True(result.Exit is 0 or 1 or 2, result.ToString());
            Assert.Single(result.Err.Split('\n'), l => l.StartsWith(expected, StringComparison.Ordinal));
            var results = result.Json().GetProperty("machines")[0].GetProperty("run").GetProperty("results").EnumerateArray().ToList();
            Assert.Contains(results, r => r.GetProperty("status").GetString() == "fail");
            // Ihr Wert steht in der kaputten Datei
            Assert.Equal("notCheckable", results.Single(r => r.GetProperty("ruleId").GetString() == ruleId).GetProperty("status").GetString());
        }
    }
}
