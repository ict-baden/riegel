// SPDX-License-Identifier: MIT
using Riegel.Core.Model;
using Riegel.Core.Services;

namespace Riegel.Core.Registers;

/// <summary>
/// Eingebaute Rollenvorlagen für den Zuschnitt (<c>templates/tailoring/*.tailoring-template.json</c>) und die Rolle, für die
/// ihre Begründungen geschrieben sind. In den Dateien steht „ganze Anlage“, weil sie die Gruppen nicht kennen; beim Import
/// gelten die Einträge für die Gruppen dieser Rolle – ein Zuschnitt für Bedienstationen nimmt sonst auch Server aus dem
/// Prüfumfang.
/// </summary>
public static class RoleTemplates
{
    /// <summary>Vorlage (Dateiname ohne Endung) → Rolle.</summary>
    public static IReadOnlyDictionary<string, MachineRole> Roles { get; } = new Dictionary<string, MachineRole>(StringComparer.OrdinalIgnoreCase)
    {
        ["hmi"] = MachineRole.Hmi,
        ["engineering-station"] = MachineRole.EngineeringStation,
        ["historian-server"] = MachineRole.Historian,
        ["jump-host"] = MachineRole.JumpHost,
    };

    /// <summary>Gruppen der Anlage mit der Rolle dieser Vorlage; leer, wenn es keine gibt oder die Vorlage keine Rolle hat.</summary>
    public static IReadOnlyList<MachineGroup> GroupsFor(Plant p, string template) =>
        Roles.TryGetValue(template, out var role) ? [.. p.Groups.Where(g => g.Role == role)] : [];

    /// <summary>
    /// Vorlage importieren wie <see cref="IRegisterService.ImportTemplate"/>; neue Zuschnitte gelten für
    /// <paramref name="groups"/> statt für den Bereich aus der Vorlage. Ohne Gruppen bleibt dieser.
    /// </summary>
    public static RegisterSet Import(IRegisterService service, RegisterSet r, string templatePath, IReadOnlyList<string> groups, ReadLimits l)
    {
        ArgumentNullException.ThrowIfNull(service);
        var updated = service.ImportTemplate(r, templatePath, l);
        if (groups.Count == 0) return updated;
        var known = r.Tailoring.Entries.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scope = new RegisterScope([], groups, false);
        return updated with
        {
            Tailoring = updated.Tailoring with { Entries = [.. updated.Tailoring.Entries.Select(t => known.Contains(t.Id) ? t : t with { Scope = scope })] },
        };
    }
}
