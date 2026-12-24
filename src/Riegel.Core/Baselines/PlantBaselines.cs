// SPDX-License-Identifier: MIT
using System.Globalization;
using Riegel.Core.Model;
using Riegel.Core.Model.Json;
using Riegel.Core.Parsing;
using Riegel.Core.Plants;
using Riegel.Core.Resources;
using Riegel.Core.Services;

namespace Riegel.Core.Baselines;

/// <summary>
/// Kunden-Baselines im Anlagenordner: <c>baselines/&lt;id&gt;.json</c> im Format <c>riegel.baseline/1</c> mit Quelle und
/// Importzeit (spec 7.6, docs/file-formats.md). Ablegen, Lesen und Verbinden mit dem Katalog – für Befehlszeile,
/// Oberfläche und Auswertung dasselbe, damit eine angenommene Baseline danach auch jeder Befehl lesen kann.
/// </summary>
public static class PlantBaselines
{
    /// <summary>
    /// Legt eine importierte Baseline ab und gibt den Pfad zurück. Vorher wird sie gelesen wie später bei jedem Befehl und
    /// mit dem eingebetteten Katalog und den vorhandenen Baselines verbunden: Scheitert das, ist es ein Fehler mit dem Code
    /// der Regel, und nichts ist geschrieben. Gibt es die ID schon: RGL-0016, außer mit <paramref name="replace"/>.
    /// </summary>
    /// <param name="language">Sprache, in der Titel und Begründungen abgelegt werden.</param>
    public static string Save(Plant plant, ImportedBaseline imported, string language, ICatalogueProvider catalogues, IBaselineImporter importer,
        bool replace = false, ReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(imported);
        ArgumentNullException.ThrowIfNull(catalogues);
        var l = limits ?? ReadLimits.Default;
        var folder = FolderOf(PlantStore.Writable(plant));
        var reference = imported.Baseline;
        if (!BaselineImporter.BaselineIdPattern().IsMatch(reference.Id)) throw RglCodesParsing.Error(RglCodesParsing.BaselineIdInvalid, reference.Id);
        var existing = Find(folder, reference.Id);
        if (existing is not null && !replace) throw RiegelException.Common(RglCodesCommon.AlreadyExists, existing);

        var file = ToFile(imported, language);
        var path = existing ?? Path.Combine(folder, FileName(reference.Id));
        var bytes = RiegelJson.SerializeToUtf8Bytes(file);
        if (bytes.Length > l.MaxBaselineCsvBytes) throw RglCodesParsing.Error(RglCodesParsing.BaselineTooLarge, Path.GetFileName(path), l.MaxBaselineCsvBytes);
        var stored = BaselineImporter.FromJson(bytes, Path.GetFileName(path), reference.Name, l, reference.ImportedAtUtc);
        catalogues.Combine(catalogues.LoadEmbedded(), [stored]);
        Combine(catalogues, [.. Load(plant, importer, l, except: path), stored]);
        RiegelJson.WriteFile(path, file);
        return path;
    }

    /// <summary>Gespeichert wird die Form riegel.baseline/1 mit den IDs des Autors (ohne „IMP-&lt;baseline&gt;-“).</summary>
    private static BaselineFile ToFile(ImportedBaseline imported, string language)
    {
        var reference = imported.Baseline;
        return new BaselineFile(SchemaIds.Baseline, reference.Id, reference.Name, null, reference.SourceFileName, reference.SourceSha256,
            reference.ImportedAtUtc,
            [.. imported.Rules.Select(r => new BaselineRule(AuthorId(reference.Id, r.Id),
                r.Title.Get(language), r.Severity, r.Category, r.Check, r.Rationale.Get(language) is { Length: > 0 } rationale ? rationale : null,
                r.References.FirstOrDefault()?.Doc))]);
    }

    private static string AuthorId(string baselineId, string ruleId)
    {
        var prefix = BaselineImporter.RuleId(baselineId, "");
        return ruleId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? ruleId[prefix.Length..] : ruleId;
    }

    /// <summary>
    /// Enthält die abgelegte Baseline schon genau das, was dieser Import ergibt: gleiche Quell-Prüfsumme und gleiche Regeln?
    /// Titel und Begründung zählen nicht, sie hängen von der Sprache beim Ablegen ab.
    /// </summary>
    public static bool IsSame(BaselineFile stored, ImportedBaseline imported)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(imported);
        if (!string.Equals(stored.SourceSha256, imported.Baseline.SourceSha256, StringComparison.OrdinalIgnoreCase)) return false;
        static IEnumerable<string> Keys(BaselineFile f) =>
            f.Rules.Select(r => string.Join("\n", r.Id, r.Severity, r.Category, RiegelJson.Serialize(r.Check))).Order(StringComparer.Ordinal);
        return Keys(stored).SequenceEqual(Keys(ToFile(imported, Localization.UiLanguage.Fallback)), StringComparer.Ordinal);
    }

    /// <summary>ID, die eine Baseline mit diesem Namen bekommt.</summary>
    public static string IdOf(string name) => BaselineImporter.Slug(name);

    /// <summary>
    /// Dieselben Regeln unter einem anderen Namen: ID aus dem Namen, Regel-IDs und Regelsatz entsprechend. Eine JSON-Quelle
    /// bringt ihre ID mit; nur so passen zwei Fassungen davon in eine Anlage.
    /// </summary>
    public static ImportedBaseline Rename(ImportedBaseline imported, string name)
    {
        ArgumentNullException.ThrowIfNull(imported);
        var (old, id) = (imported.Baseline.Id, IdOf(name));
        return new ImportedBaseline(imported.Baseline with { Id = id, Name = name.Trim() },
            [.. imported.Rules.Select(r => r with { Id = BaselineImporter.RuleId(id, AuthorId(old, r.Id)), RuleSetId = id })]);
    }

    /// <summary>
    /// Entfernt eine Baseline, ohne sie zu lesen oder zu verbinden – auch eine, an der sonst jeder Befehl scheitert. false,
    /// wenn es sie nicht gibt.
    /// </summary>
    public static bool Remove(Plant plant, string id)
    {
        var folder = FolderOf(PlantStore.Writable(plant));
        if (!IsFileId(id) || Find(folder, id) is not { } path) return false;
        File.Delete(path);
        return true;
    }

    /// <summary>Alle gespeicherten Baselines, nach ID sortiert, wie sie in den Dateien stehen. Kaputte Dateien sind ein Fehler (RGL-0004).</summary>
    public static IReadOnlyList<BaselineFile> List(Plant plant, ReadLimits? limits = null) =>
        [.. Files(FolderOf(PlantStore.Folder(plant)))
            .Select(f => RiegelJson.ReadFile<BaselineFile>(f, (limits ?? ReadLimits.Default).MaxBaselineCsvBytes))
            .OrderBy(b => b.Id, StringComparer.Ordinal)];

    /// <summary>Eingebetteter Katalog plus die Baselines der Anlage; ohne Baselines der eingebettete selbst.</summary>
    public static ICatalogue Catalogue(Plant plant, ICatalogueProvider catalogues, IBaselineImporter importer, ReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(catalogues);
        var baselines = Load(plant, importer, limits ?? ReadLimits.Default);
        return baselines.Count == 0 ? catalogues.LoadEmbedded() : Combine(catalogues, baselines);
    }

    /// <summary>
    /// Verbindet den eingebetteten Katalog mit den Baselines einer Anlage. Passt eine nicht, nennt der Fehler (mit dem Code
    /// der Regel) die Baseline und den Ausweg: Bis Riegel 1.0.0 ließ der Import Regeln zu, mit denen danach jeder Befehl
    /// scheiterte.
    /// </summary>
    internal static ICatalogue Combine(ICatalogueProvider catalogues, IReadOnlyList<ImportedBaseline> baselines)
    {
        var core = catalogues.LoadEmbedded();
        try
        {
            return catalogues.Combine(core, baselines);
        }
        catch (RiegelException)
        {
            foreach (var baseline in baselines)
            {
                try
                {
                    catalogues.Combine(core, [baseline]);
                }
                catch (RiegelException e)
                {
                    throw Unusable(baseline.Baseline.Id, e);
                }
            }
            throw;
        }
    }

    /// <summary>Fehler mit dem Code der Regel, der Baseline und dem Ausweg (entfernen, neu importieren).</summary>
    private static RiegelException Unusable(string id, RiegelException e) =>
        new(e.Code, string.Format(CultureInfo.CurrentCulture, ParsingStrings.Baseline_Unusable, id, e.Message), e);

    /// <summary>
    /// Gespeicherte Baselines als Regelsätze, nach ID sortiert; Name, Quell-Prüfsumme und Importzeit aus der Datei. Die Dateien
    /// sind selbst riegel.baseline/1 und gehen deshalb durch den Import.
    /// </summary>
    internal static IReadOnlyList<ImportedBaseline> Load(Plant? plant, IBaselineImporter importer, ReadLimits limits, string? except = null)
    {
        if (plant?.Folder is not { } folder) return [];
        var list = new List<ImportedBaseline>();
        foreach (var path in Files(FolderOf(folder)))
        {
            if (string.Equals(path, except, StringComparison.OrdinalIgnoreCase)) continue;
            BaselineFile? stored = null;
            ImportedBaseline imported;
            try
            {
                stored = RiegelJson.ReadFile<BaselineFile>(path, limits.MaxBaselineCsvBytes);
                imported = importer.Import(path, stored.Name, limits);
            }
            catch (RiegelException e)
            {
                throw Unusable(stored?.Id ?? Path.GetFileNameWithoutExtension(path), e);
            }
            var reference = imported.Baseline with
            {
                Name = stored.Name,
                SourceSha256 = string.IsNullOrWhiteSpace(stored.SourceSha256) ? imported.Baseline.SourceSha256 : stored.SourceSha256,
                SourceFileName = stored.SourceFileName ?? imported.Baseline.SourceFileName,
                ImportedAtUtc = stored.ImportedAtUtc ?? imported.Baseline.ImportedAtUtc,
            };
            list.Add(imported with { Baseline = reference });
        }
        return [.. list.OrderBy(b => b.Baseline.Id, StringComparer.Ordinal)];
    }

    // ---------------------------------------------------------------- Dateien

    private static string FolderOf(string plantFolder) => Path.Combine(plantFolder, PlantFiles.Baselines);

    private static IEnumerable<string> Files(string folder) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal) : [];

    /// <summary>Dateiname zu einer Baseline-ID; reservierten Windows-Namen („con“) steht wie überall „_“ voran.</summary>
    private static string FileName(string id) => (FileNames.Token(id) is ['_', ..] token ? token : id) + ".json";

    /// <summary>
    /// Datei einer Baseline im Ordner <c>baselines</c>, null wenn es sie nicht gibt. Die Oberfläche bis Riegel 1.0.0 fasste „--“
    /// im Dateinamen zusammen; eine solche Datei zählt nur, wenn die ID darin steht.
    /// </summary>
    internal static string? Find(string folder, string id)
    {
        foreach (var name in new[] { FileName(id), id + ".json" })
            if (File.Exists(Path.Combine(folder, name))) return Path.Combine(folder, name);
        var shortened = Path.Combine(folder, FileNames.Token(id) + ".json");
        if (!File.Exists(shortened)) return null;
        try
        {
            return RiegelJson.ReadFile<BaselineFile>(shortened, ReadLimits.Default.MaxBaselineCsvBytes).Id == id ? shortened : null;
        }
        catch (RiegelException)
        {
            return null;
        }
    }

    /// <summary>[a-z0-9-], 1–63 Zeichen: nichts, was aus dem Ordner führt.</summary>
    private static bool IsFileId(string? id) => id is { Length: >= 1 and <= 63 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
