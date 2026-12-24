// SPDX-License-Identifier: MIT
using Riegel.Core.Model;

namespace Riegel.Core.Snapshots;

/// <summary>Was an einem Bordmittel-Paket nicht lesbar war – für den Hinweis in Befehlszeile und Oberfläche.</summary>
public static class BundleProblems
{
    /// <summary>
    /// Meldungen der .reg-Dateien, die Riegel nicht vollständig lesen konnte („RGL-0263: reg/02-….reg: Zeile 11 …“). Ihr
    /// Bereich ist nicht erfasst; leer bei vollständigen Paketen und bei Exporten des Sammlers.
    /// </summary>
    public static IReadOnlyList<string> UnreadFiles(Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Origin != SnapshotOrigin.Builtin) return [];
        return [.. snapshot.Items
            .Where(i => i.Status == ItemStatus.Error && i.Error is not null && i.Key.StartsWith("reg:", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Error!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }
}
