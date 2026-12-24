// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Text;
using Riegel.Tests.TestSupport;

namespace Riegel.Tests.Infrastructure;

/// <summary>
/// Der Nachtlauf erkennt, was ohne Änderung im Repo veraltet (.github/scripts/freshness.py, Job „gate“ in build.yml):
/// Sicherheitsupdates der mitgelieferten .NET-Laufzeit stoßen einen vollen Build an, Pakete mit bekannten Lücken und eine
/// alte Build-Tabelle ergeben Warnungen. Feste Eingaben, kein Netz. Python 3 und bash gibt es auf den Runnern; lokal werden
/// die Tests ohne sie übersprungen.
/// </summary>
public sealed class NightlyChecksTests
{
    private const string Releases = """
        { "releases": [
          { "release-date": "2026-12-08", "security": true, "cve-list": [ { "cve-id": "CVE-1" }, { "cve-id": "CVE-2" } ], "runtime": { "version": "10.0.16" } },
          { "release-date": "2026-11-20", "security": false, "cve-list": [], "runtime": { "version": "10.0.15" } },
          { "release-date": "2026-11-10", "security": true, "cve-list": [ { "cve-id": "CVE-3" } ], "runtime": { "version": "10.0.14" } },
          { "release-date": "2025-10-01", "security": false, "runtime": { "version": "10.0.0-rc.2" } },
          { "release-date": "2026-10-01", "security": false, "runtime": null } ] }
        """;

    private static string Sbom(params string[] versions) =>
        "{ \"components\": [ { \"name\": \"System.Management\", \"version\": \"10.0.1\" }"
        + string.Concat(versions.Select((v, i) => $", {{ \"name\": \"Microsoft.NETCore.App.Runtime.{(i == 0 ? "win-x64" : "linux-x64")}\", \"version\": \"{v}\" }}")) + " ] }";

    private static (string Out, string Error) Freshness(TempFolder temp, string command, params string[] files)
    {
        var result = Run(PythonFactAttribute.Python!, temp.Path, null, [Path.Combine(RepoPaths.Root, ".github", "scripts", "freshness.py"), command, .. files]);
        Assert.True(result.ExitCode == 0, $"Exitcode {result.ExitCode}: {result.Error}"); // nie rot, auch bei kaputter Eingabe
        return (result.Out.Trim(), result.Error);
    }

    [PythonTheory]
    [InlineData("update", true, "10.0.15")] // Sicherheitsupdate 10.0.16
    [InlineData("current", false, "10.0.16")] // gleich
    [InlineData("update", true, "10.0.16", "10.0.14")] // die älteste ausgelieferte Laufzeit zählt
    [InlineData("unknown", true, "10.0.99")] // releases.json kennt sie nicht
    [InlineData("unknown", true)] // kein Runtime-Paket in der Stückliste
    public void Laufzeit_im_Build_gegen_die_Release_Daten(string expected, bool warning, params string[] versions)
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "sbom.json"), Sbom(versions));
        File.WriteAllText(Path.Combine(temp.Path, "releases.json"), Releases);
        var (state, log) = Freshness(temp, "runtime", "latest", "sbom.json", "releases.json");
        Assert.Equal(expected, state);
        Assert.Equal(warning, log.Contains("::warning::", StringComparison.Ordinal));
        if (expected == "update") Assert.Contains("10.0.16 vom 2026-12-08 (2 CVE)", log, StringComparison.Ordinal);
    }

    [PythonFact]
    public void Neuere_Laufzeit_ohne_Sicherheitskorrektur_stoesst_keinen_Build_an()
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "sbom.json"), Sbom("10.0.14"));
        File.WriteAllText(Path.Combine(temp.Path, "releases.json"), Releases.Replace("\"2026-12-08\", \"security\": true", "\"2026-12-08\", \"security\": false", StringComparison.Ordinal));
        var (state, log) = Freshness(temp, "runtime", "latest", "sbom.json", "releases.json");
        Assert.Equal("current", state);
        Assert.DoesNotContain("::warning::", log, StringComparison.Ordinal);
    }

    /// <summary>Netzfehler: die Datei fehlt oder ist eine Fehlerseite – Warnung, „unknown“, kein Abbruch.</summary>
    [PythonTheory]
    [InlineData(null)]
    [InlineData("<html>503</html>")]
    [InlineData("[]")]
    public void Netzfehler_ergeben_nur_eine_Warnung(string? releases)
    {
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "sbom.json"), Sbom("10.0.15"));
        if (releases is not null) File.WriteAllText(Path.Combine(temp.Path, "releases.json"), releases);
        var (state, log) = Freshness(temp, "runtime", "latest", "sbom.json", "releases.json");
        Assert.Equal("unknown", state);
        Assert.Contains("::warning::", log, StringComparison.Ordinal);
        Assert.Contains("nicht geprüft", log, StringComparison.Ordinal);
    }

    [PythonFact]
    public void Pakete_mit_bekannten_Luecken_werden_einmal_je_Paket_gemeldet()
    {
        // Form der Ausgabe von dotnet list package --vulnerable --include-transitive --format json (SDK 10.0.302)
        const string vulnerable = """
            { "version": 1, "projects": [ { "path": "/repo/src/A/A.csproj", "frameworks": [
              { "framework": "net10.0", "topLevelPackages": [ { "id": "Beispiel.Paket", "requestedVersion": "8.0.1", "resolvedVersion": "8.0.1",
                "vulnerabilities": [ { "severity": "High", "advisoryurl": "https://github.com/advisories/GHSA-xxxx" } ] } ] },
              { "framework": "net10.0-windows", "transitivePackages": [ { "id": "Beispiel.Paket", "resolvedVersion": "8.0.1",
                "vulnerabilities": [ { "severity": "High", "advisoryurl": "https://github.com/advisories/GHSA-xxxx" } ] } ] } ] } ] }
            """;
        using var temp = new TempFolder();
        File.WriteAllText(Path.Combine(temp.Path, "a.json"), vulnerable);
        File.WriteAllText(Path.Combine(temp.Path, "b.json"), """{ "version": 1, "projects": [ { "path": "/repo/src/B/B.csproj" } ] }""");
        File.WriteAllText(Path.Combine(temp.Path, "c.json"), """{ "version": 1, "problems": [ { "text": "Restore failed.", "level": "error" } ] }""");
        var line = Assert.Single(Freshness(temp, "packages", "a.json", "b.json").Error.Split('\n'), l => l.StartsWith("::warning::", StringComparison.Ordinal));
        Assert.Contains("Beispiel.Paket 8.0.1", line, StringComparison.Ordinal);
        Assert.Contains("A.csproj", line, StringComparison.Ordinal);
        Assert.DoesNotContain("::warning::", Freshness(temp, "packages", "b.json").Error, StringComparison.Ordinal);
        Assert.Contains("nicht geprüft", Freshness(temp, "packages", "c.json").Error, StringComparison.Ordinal);
    }

    [PythonTheory]
    [InlineData(40, false)]
    [InlineData(41, true)]
    public void Build_Tabelle_warnt_ab_41_Tagen(int days, bool warning)
    {
        using var temp = new TempFolder();
        var newest = Rules.A.RuleData.Builds.Builds.SelectMany(b => b.Releases).Max(r => r.Date);
        var (_, log) = Freshness(temp, "builds", Path.Combine(RepoPaths.Rules, "lifecycle", "builds.json"), newest.AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(warning, log.Contains("::warning::", StringComparison.Ordinal));
    }

    /// <summary>
    /// Der Schritt „Umfang bestimmen“ mit einem gh-Ersatz: „latest“ steht auf <paramref name="built"/>, geändert ist
    /// <paramref name="changed"/>, gebaut wird der Commit „neu“.
    /// </summary>
    [BashTheory]
    [InlineData("neu", "", "current", "false", "false")] // nichts Neues
    [InlineData("neu", "", "update", "true", "true")] // nichts Neues, aber ein Sicherheitsupdate der Laufzeit
    [InlineData("neu", "", "unknown", "false", "false")] // Netzfehler stößt keinen Build an
    [InlineData("alt", "docs/readme.md", "current", "false", "false")] // nur Doku
    [InlineData("alt", "docs/readme.md", "update", "true", "true")]
    [InlineData("alt", "src/Riegel.Core/X.cs", "current", "true", "true")]
    [InlineData("alt", "src/Riegel.Core/X.cs", "", "true", "true")]
    public void Nachtlauf_baut_voll_bei_neuen_Commits_oder_einem_Sicherheitsupdate_der_Laufzeit(string built, string changed, string runtime, string run, string full)
    {
        using var temp = new TempFolder();
        var workflow = File.ReadAllText(Path.Combine(RepoPaths.Root, ".github", "workflows", "build.yml")).ReplaceLineEndings("\n");
        File.WriteAllText(Path.Combine(temp.Path, "gate.sh"), Step(workflow, "Umfang bestimmen"), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(temp.Path, "gh"), $"#!/bin/sh\ncase \"$2\" in\n*/git/ref/*) echo {built} ;;\n*/compare/*) echo '{changed}' ;;\n*) exit 1 ;;\nesac\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(temp.Path, "output"), "");
        var docPaths = workflow.Split('\n').Single(l => l.TrimStart().StartsWith("DOC_PATHS:", StringComparison.Ordinal)).Split('\'')[1];
        var result = Run(BashTheoryAttribute.Bash!, temp.Path, new()
        {
            ["EVENT"] = "schedule", ["RUNTIME"] = runtime, ["GITHUB_SHA"] = "neu", ["GITHUB_REPOSITORY"] = "beispiel/riegel", ["DOC_PATHS"] = docPaths,
            ["GITHUB_OUTPUT"] = "output", ["MSG"] = "", ["ACTION"] = "", ["LABEL"] = "", ["LABELS"] = "", ["PR"] = "", ["FULL_PATHS"] = "^$", ["GITHUB_REF_TYPE"] = "branch",
        }, ["-c", "chmod +x gh; export PATH=\"$PWD:$PATH\"; bash -e gate.sh"]);
        Assert.True(result.ExitCode == 0, result.Out + result.Error);
        Assert.Equal([$"run={run}", $"full={full}"], File.ReadAllLines(Path.Combine(temp.Path, "output")));
    }

    /// <summary>Der run-Block eines Schritts aus dem Workflow, ohne Einrückung.</summary>
    private static string Step(string workflow, string name)
    {
        var lines = workflow.Split('\n');
        int start = Array.FindIndex(lines, l => l.Trim() == "- name: " + name);
        Assert.True(start >= 0, $"Schritt „{name}“ fehlt");
        int run = Array.FindIndex(lines, start, l => l.Trim() == "run: |");
        int indent = lines[run].Length - lines[run].TrimStart().Length + 2;
        return string.Join('\n', lines.Skip(run + 1).TakeWhile(l => l.Length == 0 || l.StartsWith(new string(' ', indent), StringComparison.Ordinal))
            .Select(l => l.Length == 0 ? l : l[indent..])) + "\n";
    }

    private static (int ExitCode, string Out, string Error) Run(string file, string folder, Dictionary<string, string>? environment, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var (name, value) in environment ?? []) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException(file); }
        return (process.ExitCode, stdout.Result.ReplaceLineEndings("\n"), stderr.Result.ReplaceLineEndings("\n"));
    }
}

/// <summary>Test, der Python 3 braucht: lokal ohne Python übersprungen, in der CI rot.</summary>
public sealed class PythonFactAttribute : FactAttribute
{
    /// <summary>Das erste, das wirklich startet: Ohne Python liegt unter Windows oft nur der Verweis auf den Store im PATH.</summary>
    internal static string? Python { get; } = OnPath(OperatingSystem.IsWindows() ? ["python.exe", "python3.exe"] : ["python3"]).FirstOrDefault(IsPython3);

    public PythonFactAttribute()
    {
        if (Python is null && !BuiltTool.InCi) Skip = "Python 3 ist nicht installiert.";
    }

    internal static IEnumerable<string> OnPath(string[] names) => names
        .SelectMany(n => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(d => Path.Combine(d.Trim('"'), n)))
        .Where(File.Exists);

    private static bool IsPython3(string file)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(file, "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            var version = process.StandardOutput.ReadToEnd();
            return process.WaitForExit(10_000) && process.ExitCode == 0 && version.StartsWith("Python 3.", StringComparison.Ordinal);
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>Wie <see cref="PythonFactAttribute"/>, mit Testdaten.</summary>
public sealed class PythonTheoryAttribute : TheoryAttribute
{
    public PythonTheoryAttribute()
    {
        if (PythonFactAttribute.Python is null && !BuiltTool.InCi) Skip = "Python 3 ist nicht installiert.";
    }
}

/// <summary>Test, der bash braucht (Linux, sonst Git für Windows): lokal ohne bash übersprungen, in der CI rot.</summary>
public sealed class BashTheoryAttribute : TheoryAttribute
{
    /// <summary>Unter Windows nur Git Bash: bash.exe in System32 ist WSL.</summary>
    internal static string? Bash { get; } = OperatingSystem.IsWindows()
        ? new[] { @"C:\Program Files\Git\bin\bash.exe" }.FirstOrDefault(File.Exists)
        : PythonFactAttribute.OnPath(["bash"]).FirstOrDefault();

    public BashTheoryAttribute()
    {
        if (Bash is null && !BuiltTool.InCi) Skip = "bash ist nicht installiert.";
    }
}
