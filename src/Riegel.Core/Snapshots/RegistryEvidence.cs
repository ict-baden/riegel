// SPDX-License-Identifier: MIT
using Riegel.Core.Model;

namespace Riegel.Core.Snapshots;

/// <summary>Beleglage eines Registry-Schlüssels (spec 2.4 Punkt 1, auf Schlüsselebene).</summary>
internal enum KeyEvidence
{
    /// <summary>Eintrag Ok/ValueMissing, nicht abgeschnitten.</summary>
    Present,

    /// <summary>Nachweislich nicht vorhanden: KeyMissing oder kein Eintrag, und der Schlüssel liegt in einem abgedeckten,
    /// vollständigen, nicht verweigerten Bereich.</summary>
    NotSet,

    /// <summary>Alles andere (verweigert, Fehler, nicht erfasst, abgeschnitten, außerhalb der Abdeckung).</summary>
    Unavailable,
}

/// <summary>
/// Schlüssel-Belege aus Einträgen und Abdeckung eines Exports – dieselben Regeln wie in der Auswertung (spec 2.4,
/// docs/file-formats.md „Coverage and what missing means“). Die Leser brauchen sie, um abgeleitete Einträge
/// (Firewall-Regeln aus der Registry) nur aus belastbaren Daten zu bilden.
/// </summary>
internal sealed class RegistryEvidence
{
    private readonly Dictionary<string, SnapshotItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CoverageEntry>> _coverage = new(StringComparer.OrdinalIgnoreCase);

    internal RegistryEvidence(Snapshot snapshot)
    {
        foreach (var item in snapshot.Items)
            if (item.Key.StartsWith("reg:", StringComparison.OrdinalIgnoreCase)) _items.TryAdd(Normalize(item.Key[4..]), item);
        foreach (var entry in snapshot.Coverage)
        {
            var root = Normalize(entry.Root);
            if (!_coverage.TryGetValue(root, out var entries)) _coverage[root] = entries = [];
            entries.Add(entry);
        }
    }

    /// <summary>Eintrag zu einem Schlüssel (<c>HKLM\…</c>), falls vorhanden.</summary>
    internal SnapshotItem? Item(string keyPath) => _items.TryGetValue(Normalize(keyPath), out var item) ? item : null;

    /// <summary>Beleglage des Schlüssels.</summary>
    internal KeyEvidence Classify(string keyPath, out SnapshotItem? item)
    {
        item = Item(keyPath);
        if (item is not null)
        {
            if (item.Truncated) return KeyEvidence.Unavailable;
            if (item.Status is ItemStatus.Ok or ItemStatus.ValueMissing) return KeyEvidence.Present;
            if (item.Status != ItemStatus.KeyMissing) return KeyEvidence.Unavailable;
        }
        return Covered(keyPath) ? KeyEvidence.NotSet : KeyEvidence.Unavailable;
    }

    /// <summary>Liegt der Schlüssel in einem vollständigen, nicht verweigerten Bereich der Abdeckung?</summary>
    internal bool Covered(string keyPath)
    {
        var path = Normalize(keyPath);
        int depth = 0;
        // Vom Schlüssel selbst nach oben: ein Bereich deckt ihn ab, wenn er so tief reicht
        foreach (var root in SelfAndAncestors(path))
        {
            if (_coverage.TryGetValue(root, out var entries))
                foreach (var entry in entries)
                    if ((depth == 0 || entry.Recursive) && depth <= entry.MaxDepth && entry.Complete
                        && !entry.DeniedSubkeys.Any(d => IsSameOrBelow(path, Normalize(d)))) return true;
            depth++;
        }
        return false;
    }

    /// <summary>Der Schlüssel und seine Eltern bis zum Hive.</summary>
    internal static IEnumerable<string> SelfAndAncestors(string path)
    {
        yield return path;
        for (int cut = path.LastIndexOf('\\'); cut > 0; cut = path.LastIndexOf('\\', cut - 1)) yield return path[..cut];
    }

    private static bool IsSameOrBelow(string path, string ancestor) =>
        string.Equals(path, ancestor, StringComparison.OrdinalIgnoreCase) || path.StartsWith(ancestor + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>„HKLM\…“ ohne „\“ am Ende; „reg:“ wird vorher abgeschnitten.</summary>
    internal static string Normalize(string keyPath)
    {
        var k = keyPath.StartsWith("reg:", StringComparison.OrdinalIgnoreCase) ? keyPath[4..] : keyPath;
        return k.TrimEnd('\\');
    }
}
