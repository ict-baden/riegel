// SPDX-License-Identifier: MIT
using System.Globalization;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;

namespace Riegel.Core.Snapshots;

/// <summary>
/// Die geschwärzte Fassung eines Exports als Datei. Der Sammler schreibt die Rohdaten von secedit, gpresult und
/// Registry.pol unverändert auf den Datenträger; im Anlagenordner und damit im Nachweispaket soll liegen, was auch der
/// Leser sieht. Gleicher Export, gleiche Bytes – unabhängig von der Sprache der Oberfläche.
/// </summary>
internal static class SnapshotRedaction
{
    /// <summary>
    /// Bytes der geschwärzten Fassung (<see cref="RiegelJson"/>, nicht gepackt), null wenn der Export nichts zu schwärzen
    /// enthält. Unlesbare Rohdaten zählen als geheim: Ihr Inhalt fällt weg, es bleibt der Fehler.
    /// </summary>
    internal static byte[]? Redacted(byte[] content, string source, ReadLimits limits)
    {
        var (snapshot, changed) = Clean(content, source, limits);
        if (!changed) return null;
        var bytes = RiegelJson.SerializeToUtf8Bytes(snapshot);
        return bytes.Length <= limits.MaxSnapshotBytes ? bytes
            : throw RglCodesParsing.Error(RglCodesParsing.SnapshotTooLarge, source, limits.MaxSnapshotBytes);
    }

    /// <summary>Derselbe Export, höchstens verschieden geschwärzt (zum Beispiel von einer älteren Version abgelegt)?</summary>
    internal static bool SameExport(byte[] a, byte[] b, string source, ReadLimits limits) =>
        RiegelJson.SerializeToUtf8Bytes(Clean(a, source, limits).Snapshot).AsSpan()
            .SequenceEqual(RiegelJson.SerializeToUtf8Bytes(Clean(b, source, limits).Snapshot));

    private static (Snapshot Snapshot, bool Changed) Clean(byte[] content, string source, ReadLimits limits)
    {
        var (format, texts) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);
        try
        {
            // Auch eine Datei aus dem Anlagenordner ist eine feindliche Eingabe
            var snapshot = RiegelJson.Deserialize<Snapshot>(SnapshotReader.Unpack(content, source, limits));
            SnapshotReader.Validate(snapshot, limits, source);
            return DerivedItems.WithoutSecrets(snapshot, limits);
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (format, texts); }
    }
}
