// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text;
using Riegel.Core.Model;

namespace Riegel.Core.Parsing;

/// <summary>Eine gelesene .reg-Datei: Schlüssel in Dateireihenfolge.</summary>
internal sealed record RegFile(bool Unicode, IReadOnlyList<RegKeyData> Keys);

/// <summary>
/// Leser für Exporte von <c>reg export</c> / regedit: „Windows Registry Editor Version 5.00“ (UTF-16 LE mit BOM) und
/// „REGEDIT4“ (ANSI). Schlüsselzeilen <c>[HKEY_LOCAL_MACHINE\…]</c>, Wertzeilen <c>"Name"=…</c> bzw. <c>@=…</c> mit
/// <c>"Text"</c>, <c>dword:xxxxxxxx</c>, <c>hex:…</c> (REG_BINARY) und <c>hex(n):…</c> (n = Typzahl hexadezimal, z. B.
/// hex(2) REG_EXPAND_SZ, hex(7) REG_MULTI_SZ, hex(b) REG_QWORD), Fortsetzungszeilen mit „\“ am Ende. Zeilenumbrüche in
/// einem Text schreibt <c>reg export</c> roh zwischen die Anführungszeichen. Löschzeilen (<c>[-…]</c>, <c>=-</c>), andere
/// Hives als HKLM und jede unbekannte Zeile sind Fehler (RGL-0263): ein Export, den Riegel nicht vollständig versteht,
/// darf keine Abdeckung „vollständig“ begründen.
/// </summary>
internal static class RegFileParser
{
    private const string Header5 = "Windows Registry Editor Version 5.00";
    private const string Header4 = "REGEDIT4";
    private const string Hklm = "HKEY_LOCAL_MACHINE";

    /// <summary>So viele Ebenen hat ein Registry-Pfad höchstens (Microsoft, „Registry element size limits“).</summary>
    private const int MaxLevels = 512;

    /// <summary>Datei lesen (Bytes inkl. BOM).</summary>
    internal static RegFile Parse(byte[] bytes, string source, int maxValues, int maxStringChars)
    {
        string text;
        bool unicode;
        switch (TextFiles.DetectBom(bytes))
        {
            case TextFiles.Bom.Utf16Le:
                text = TextFiles.DecodeUtf16(bytes.AsSpan(2), source);
                unicode = true;
                break;
            case TextFiles.Bom.Utf8:
                text = TextFiles.DecodeUtf8(bytes.AsSpan(3), source);
                unicode = true;
                break;
            case TextFiles.Bom.Utf16Be:
                throw RglCodesParsing.Error(RglCodesParsing.InvalidEncoding, source, "UTF-16 BE");
            default:
                // REGEDIT4 ist ANSI; Zeichen außerhalb ASCII kommen nur in Namen und Texten vor
                text = Encoding.Latin1.GetString(bytes);
                unicode = false;
                break;
        }
        return ParseText(text, unicode, source, maxValues, maxStringChars);
    }

    /// <summary>
    /// Der erste Schlüssel einer .reg-Datei, auch wenn sie sonst nicht lesbar ist – <c>reg export</c> nennt dort den
    /// exportierten Schlüssel. null, wenn keiner zu erkennen ist. Nur zum Benennen des fehlenden Bereichs, nie als Beleg.
    /// </summary>
    internal static string? FirstKey(byte[] bytes)
    {
        var text = TextFiles.DetectBom(bytes) switch
        {
            TextFiles.Bom.Utf16Le => Encoding.Unicode.GetString(bytes.AsSpan(2)),
            TextFiles.Bom.Utf16Be => Encoding.BigEndianUnicode.GetString(bytes.AsSpan(2)),
            TextFiles.Bom.Utf8 => Encoding.UTF8.GetString(bytes.AsSpan(3)),
            _ => Encoding.Latin1.GetString(bytes),
        };
        foreach (var (start, end) in TextFiles.LineRanges(text))
        {
            var line = text[start..end].Trim();
            if (line.Length == 0 || line[0] == ';' || line is Header5 or Header4) continue;
            if (line[0] != '[' || line[^1] != ']') return null;
            try { return NormalizeKey(line[1..^1], "", 0); }
            catch (RiegelException) { return null; }
        }
        return null;
    }

    internal static RegFile ParseText(string text, bool unicode, string source, int maxValues, int maxStringChars)
    {
        var lines = TextFiles.LineRanges(text);
        string Line(int i) => text[lines[i].Start..lines[i].End].Trim();
        int index = 0;
        while (index < lines.Count && Line(index).Length == 0) index++;
        if (index >= lines.Count) throw Invalid(source, 1);
        var header = Line(index);
        if (header == Header5)
        {
            if (!unicode) throw RglCodesParsing.Error(RglCodesParsing.InvalidEncoding, source, "UTF-16 LE (BOM FF FE)");
        }
        else if (header == Header4)
        {
            if (unicode) throw Invalid(source, index + 1);
        }
        else
        {
            throw Invalid(source, index + 1);
        }
        index++;
        var keys = new List<RegKeyData>();
        var byPath = new Dictionary<string, RegKeyData>(StringComparer.OrdinalIgnoreCase);
        RegKeyData? current = null;
        int values = 0;
        for (; index < lines.Count; index++)
        {
            int lineNumber = index + 1;
            var trimmed = Line(index);
            if (trimmed.Length == 0 || trimmed[0] == ';') continue;
            if (trimmed[0] == '[')
            {
                if (trimmed[^1] != ']' || trimmed.Length < 3 || trimmed[1] == '-') throw Invalid(source, lineNumber);
                var path = NormalizeKey(trimmed[1..^1], source, lineNumber);
                if (!byPath.TryGetValue(path, out current))
                {
                    current = new RegKeyData(path);
                    byPath[path] = current;
                    keys.Add(current);
                }
                continue;
            }
            if (current is null) throw Invalid(source, lineNumber);
            int eq = FindAssignment(trimmed);
            if (eq < 0) throw Invalid(source, lineNumber);
            var name = trimmed[0] == '@' ? "" : Unescape(trimmed[1..(eq - 1)], source, lineNumber);
            var data = trimmed[(eq + 1)..].TrimStart();
            RegValue value;
            if (data.StartsWith('"'))
            {
                // Im Rohtext lesen: Leerzeichen am Zeilenende gehören zum Text, wenn er erst in einer späteren Zeile endet
                int open = text.IndexOf('"', text.IndexOf(trimmed[0], lines[index].Start) + eq + 1);
                int close = ClosingQuote(text, open);
                if (close < 0) throw Invalid(source, lineNumber);
                while (lines[index].End <= close) index++;
                if (!string.IsNullOrWhiteSpace(text[(close + 1)..lines[index].End])) throw Invalid(source, lineNumber);
                // reg export schreibt im Textmodus: LF im Wert steht als CR LF in der Datei, CR LF als CR CR LF
                var raw = text[(open + 1)..close].Replace("\r\n", "\n", StringComparison.Ordinal);
                value = RegValue.String(Unescape(raw, source, lineNumber));
            }
            else
            {
                // Fortsetzungszeilen (hex-Daten, „\“ am Ende) zusammensetzen
                if (data.EndsWith('\\') && data.StartsWith("hex", StringComparison.OrdinalIgnoreCase))
                {
                    var logical = new StringBuilder(data);
                    while (logical.Length > 0 && logical[^1] == '\\')
                    {
                        logical.Length--;
                        if (++index >= lines.Count) throw Invalid(source, lineNumber);
                        logical.Append(Line(index));
                        if (logical.Length > 64L * maxStringChars) throw Invalid(source, lineNumber);
                    }
                    data = logical.ToString();
                }
                value = ParseData(data, unicode, source, lineNumber);
            }
            if (++values > maxValues) throw RglCodesParsing.Error(RglCodesParsing.TooManyItems, source, maxValues);
            current.Set(name, value);
        }
        // Unterschlüssel aus den Pfaden
        foreach (var key in keys)
        {
            int cut = key.Path.LastIndexOf('\\');
            if (cut > 0 && byPath.TryGetValue(key.Path[..cut], out var parent)) parent.Subkeys!.Add(key.Path[(cut + 1)..]);
        }
        return new RegFile(unicode, keys);
    }

    /// <summary>Position des nicht maskierten Anführungszeichens, das den Text ab <paramref name="open"/> schließt; -1 wenn keines.</summary>
    private static int ClosingQuote(string text, int open)
    {
        for (int i = open + 1; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '\\' or '"') { i++; continue; }
            if (text[i] == '"') return i;
        }
        return -1;
    }

    /// <summary>„HKEY_LOCAL_MACHINE\…“ → „HKLM\…“; andere Hives sind nicht erlaubt.</summary>
    private static string NormalizeKey(string key, string source, int lineNumber)
    {
        key = key.Trim();
        if (key.Equals(Hklm, StringComparison.OrdinalIgnoreCase)) return "HKLM";
        if (!key.StartsWith(Hklm + "\\", StringComparison.OrdinalIgnoreCase)) throw Invalid(source, lineNumber);
        var rest = key[(Hklm.Length + 1)..].TrimEnd('\\');
        if (rest.Length == 0 || rest.Contains("\\\\", StringComparison.Ordinal) || rest.AsSpan().Count('\\') >= MaxLevels
            || TextFiles.HasControlCharacters(rest)) throw Invalid(source, lineNumber);
        return @"HKLM\" + rest;
    }

    /// <summary>Position des „=“ nach dem Namen (Name in Anführungszeichen mit \" und \\ oder „@“); -1 wenn keiner.</summary>
    private static int FindAssignment(string line)
    {
        if (line.StartsWith('@')) return line.Length > 1 && line[1] == '=' ? 1 : -1;
        if (!line.StartsWith('"')) return -1;
        for (int i = 1; i < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] == '"') return i + 1 < line.Length && line[i + 1] == '=' ? i + 1 : -1;
        }
        return -1;
    }

    /// <summary>Daten nach dem „=“ außer Texten: dword, hex und hex(n); „-“ (Löschen) und alles andere ist ein Fehler.</summary>
    private static RegValue ParseData(string data, bool unicode, string source, int lineNumber)
    {
        try
        {
            if (data.StartsWith("dword:", StringComparison.OrdinalIgnoreCase))
            {
                var hex = data[6..];
                if (hex.Length is 0 or > 8 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var d))
                    throw Invalid(source, lineNumber);
                return RegValue.Dword(d);
            }
            if (data.StartsWith("hex", StringComparison.OrdinalIgnoreCase))
            {
                uint type = RegTypes.Binary;
                int colon = data.IndexOf(':');
                if (colon < 0) throw Invalid(source, lineNumber);
                var prefix = data[..colon];
                if (prefix.Length > 3)
                {
                    if (prefix[3] != '(' || prefix[^1] != ')' ||
                        !uint.TryParse(prefix[4..^1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out type))
                        throw Invalid(source, lineNumber);
                }
                else if (!prefix.Equals("hex", StringComparison.OrdinalIgnoreCase))
                {
                    throw Invalid(source, lineNumber);
                }
                var bytes = ParseHexBytes(data[(colon + 1)..], source, lineNumber);
                if (type == RegTypes.DwordBigEndian)
                {
                    if (bytes.Length != 4) throw Invalid(source, lineNumber);
                    return RegValue.Bytes("unknown", bytes);
                }
                return RegValue.FromRaw(type, bytes, unicode);
            }
        }
        catch (FormatException)
        {
            throw Invalid(source, lineNumber);
        }
        throw Invalid(source, lineNumber);
    }

    private static byte[] ParseHexBytes(string text, string source, int lineNumber)
    {
        text = text.Trim();
        if (text.Length == 0) return [];
        var parts = text.Split(',');
        var bytes = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i].Trim();
            if (p.Length is 0 or > 2 || !byte.TryParse(p, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
                throw Invalid(source, lineNumber);
        }
        return bytes;
    }

    /// <summary>\\ → \ und \" → " (wie regedit schreibt); jedes andere \x bleibt unverändert.</summary>
    private static string Unescape(string text, string source, int lineNumber)
    {
        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] is '\\' or '"')
            {
                builder.Append(text[++i]);
                continue;
            }
            if (c == '"') throw Invalid(source, lineNumber);
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static RiegelException Invalid(string source, int lineNumber) =>
        RglCodesParsing.Error(RglCodesParsing.RegFileInvalid, source, lineNumber);
}
