// SPDX-License-Identifier: MIT
using System.Text;

namespace Riegel.Tests.TestSupport;

/// <summary>Veränderbare Kopien der Bordmittel-Fixtures und ihrer .reg-Dateien (UTF-16 LE mit BOM, Zeilenenden wie geschrieben).</summary>
internal static class BundleCopy
{
    /// <summary>Kopie des Windows-7-Pakets im Ordner <paramref name="name"/>.</summary>
    public static string Create(TempFolder temp, string name = "PG-ALT-01_20261010.riegel-builtin")
    {
        var folder = Path.Combine(temp.Path, name);
        CopyDirectory(Path.Combine(RepoPaths.SyntheticFixtures, "PG-ALT-01_20261010.riegel-builtin"), folder);
        return folder;
    }

    public static string RegText(string folder, string file) => Encoding.Unicode.GetString(File.ReadAllBytes(Path.Combine(folder, "reg", file))[2..]);

    public static void WriteReg(string folder, string file, string text) =>
        File.WriteAllBytes(Path.Combine(folder, "reg", file), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)]);

    /// <summary>Eine Zeile anhängen, die kein Registry-Export enthält.</summary>
    public static void Break(string folder, string file) => WriteReg(folder, file, RegText(folder, file).TrimEnd() + "\r\n\"X\"=dword:zz\r\n");

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var dir in Directory.EnumerateDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
