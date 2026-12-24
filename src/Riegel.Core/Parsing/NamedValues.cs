// SPDX-License-Identifier: MIT
namespace Riegel.Core.Parsing;

/// <summary>
/// Benannte Werte in Lesereihenfolge, Namen ohne Groß/klein: ein gleicher Name ersetzt den Wert an seiner Stelle und behält
/// die erste Schreibweise. Mit Verzeichnis neben der Liste, damit eine präparierte Datei mit Hunderttausenden Namen das
/// Lesen nicht quadratisch verlangsamt.
/// </summary>
internal sealed class NamedValues<T>
{
    private readonly List<KeyValuePair<string, T>> _items = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<KeyValuePair<string, T>> Items => _items;

    internal void Set(string name, T value)
    {
        if (_index.TryGetValue(name, out int at)) _items[at] = new(_items[at].Key, value);
        else
        {
            _index[name] = _items.Count;
            _items.Add(new(name, value));
        }
    }

    internal T? Find(string name) => _index.TryGetValue(name, out int at) ? _items[at].Value : default;
}
