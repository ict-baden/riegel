// SPDX-License-Identifier: MIT
using System.Text;

namespace Riegel.Commands.Output;

/// <summary>
/// Texte aus fremden Dateien (Nachweispaket, Export, Register) für das Terminal: ohne Steuerzeichen. Sonst könnte ein
/// Istwert mit ESC-Folgen den Bildschirm löschen und ein „reproduziert“ vortäuschen, ein Zeilenumbruch eine eigene Zeile
/// für Icinga schreiben und ein Schreibrichtungszeichen Teile der Zeile vertauschen. In JSON stehen die Werte unverändert.
/// </summary>
internal static class TerminalText
{
    /// <summary>Ein Wert innerhalb einer Zeile: Umbrüche und Tabulatoren werden zu einem Leerzeichen, andere Steuerzeichen zu „?“.</summary>
    public static string Value(string text) => Replace(text, lines: false);

    /// <summary>Ein fertiger Text: Umbrüche und Tabulatoren aus den Sprachdateien bleiben.</summary>
    public static string Lines(string text) => Replace(text, lines: true);

    private static string Replace(string text, bool lines)
    {
        if (!text.Any(c => IsControl(c) && !(lines && IsLayout(c)))) return text;
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!IsControl(c) || (lines && IsLayout(c))) result.Append(c);
            else if (!IsBreak(c)) result.Append('?');
            else if (c != '\n' || i == 0 || text[i - 1] != '\r') result.Append(' '); // CR LF ist ein Umbruch
        }
        return result.ToString();
    }

    private static bool IsLayout(char c) => c is '\r' or '\n' or '\t';

    private static bool IsBreak(char c) => c is (>= '\t' and <= '\r') or '\u0085' or '\u2028' or '\u2029';

    /// <summary>C0, DEL, C1, Zeilen- und Absatztrenner, Zeichen für die Schreibrichtung.</summary>
    private static bool IsControl(char c) => char.IsControl(c)
        || c is '\u2028' or '\u2029' or '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
