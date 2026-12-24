// SPDX-License-Identifier: MIT
using Riegel.Core.Model;

namespace Riegel.Core.Registers;

/// <summary>
/// Welcher Eintrag eines Registers für Regel und Rechner gilt – dieselbe Wahl wie in der Auswertung: genauester
/// Geltungsbereich (Rechner vor Gruppe vor Anlage), dann jüngste Freigabe. Für die Oberfläche, die einen Eintrag schon
/// kennen muss, bevor der Rechner neu ausgewertet ist.
/// </summary>
public static class RegisterLookup
{
    /// <summary>Kennzeichen eines Ergebnisses, die nur aus den Registern kommen.</summary>
    public const ResultFlags Flags = RegisterApplier.FromRegisters;

    public static ExceptionEntry? Exception(RegisterSet r, Plant p, string host, string ruleId) =>
        RegisterApplier.Best(r.Exceptions.Exceptions, e => e.RuleId, e => e.Scope, e => e.Approval, ruleId, host, RegisterRules.GroupOf(p, host));

    public static TailoringEntry? Tailoring(RegisterSet r, Plant p, string host, string ruleId) =>
        RegisterApplier.Best(r.Tailoring.Entries, t => t.RuleId, t => t.Scope, t => t.Approval, ruleId, host, RegisterRules.GroupOf(p, host));

    /// <summary>Geplante vor erledigten Maßnahmen, verworfene nie.</summary>
    public static MeasureEntry? Measure(RegisterSet r, Plant p, string host, string ruleId) =>
        RegisterApplier.BestMeasure(r.Measures.Measures, ruleId, host, RegisterRules.GroupOf(p, host));
}
