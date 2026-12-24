// SPDX-License-Identifier: MIT
using Riegel.Core.Baselines;
using Riegel.Core.Model;
using Riegel.Core.Services;

namespace Riegel.Core.Runs;

/// <summary>
/// Der Katalog, mit dem eine Anlage ausgewertet wird: eingebetteter Katalog plus die importierten Kunden-Baselines
/// unter <c>baselines/&lt;id&gt;.json</c> (spec 2.15, <see cref="PlantBaselines"/>).
/// </summary>
internal static class PlantCatalogue
{
    public static (ICatalogue Catalogue, IReadOnlyList<BaselineRef> Baselines) For(RiegelServices services, Plant? plant, ICatalogue? given,
        ReadLimits limits)
    {
        if (given is not null) return (given, []);
        var imported = PlantBaselines.Load(plant, services.Baselines, limits);
        if (imported.Count == 0) return (services.Catalogue.LoadEmbedded(), []);
        return (PlantBaselines.Combine(services.Catalogue, imported), [.. imported.Select(b => b.Baseline)]);
    }
}
