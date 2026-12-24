// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using Riegel.Core.Catalogue;
using Riegel.Core.Evaluation;
using Riegel.Core.Model;
using Riegel.Core.Parsing;

namespace Riegel.Core.Evidence;

/// <summary>Eine Änderung der Auswertung: gleicher Export, gleiche Regel, anderes Ergebnis oder andere Detailtexte.</summary>
/// <param name="Version">Erste Riegel-Version mit der geänderten Auswertung (x.y.z).</param>
/// <param name="Affects">Ob ein einzelner Prüfschritt betroffen ist (<see cref="EngineChanges"/> prüft auch verknüpfte).</param>
internal sealed record EngineChange(string Version, Func<CheckSpec, bool> Affects);

/// <summary>
/// Welche Prüfungen Riegel seit welcher Version anders auswertet. <c>verify</c> wertet mit der laufenden Version aus: Ohne
/// diese Liste sähe jede Korrektur der Auswertung in einem Paket einer älteren Version wie eine Manipulation aus
/// (Exitcode 2). Mit ihr gilt eine Abweichung, die nur solche Prüfungen betrifft, als „Auswertung geändert“ – nicht
/// nachgeprüft (Exitcode 1), nie als reproduziert: Die Versionsangabe im Paket ist nicht fälschungssicher.
/// Wer die Auswertung oder ihre Detailtexte ändert, trägt es hier ein (docs/development.md).
/// </summary>
internal sealed partial class EngineChanges(IReadOnlyList<EngineChange> changes)
{
    /// <summary>Änderungen der ausgelieferten Auswertung; Prüfart statt Regel-ID, damit auch Kunden-Baselines erfasst sind.</summary>
    public static EngineChanges Released { get; } = new(
    [
        // FW-11: „alle Ports“ für fremde Programme, Dienste und Store-Apps ist keine Freigabe von RDP, SMB oder WinRM
        new("1.1.0", c => c is FirewallExposureCheck),
        // LIFE-02: neuer als der letzte Eintrag der Build-Tabelle ist höchstens so alt wie dieser; anderer Text, wenn auch der zu alt ist
        new("1.1.0", c => c is UpdateAgeCheck),
        // GPO-Baselines: der Name eines umbenannten Kontos steht im Sollwert mit Anführungszeichen, verglichen wird ohne
        new("1.1.0", c => c is SeceditCheck { ValueKind: SeceditValueKind.String } s && PolicyExpected.IsQuoted(s.Expected)),
        // GPO-Baselines: Kennwortalter und Sperrdauer -1 verlangen „unbegrenzt“ und sind damit erfüllt
        new("1.1.0", c => c is AccountPolicyCheck
        {
            Field: AccountPolicyField.MaxPwAgeDays or AccountPolicyField.LockoutDurationMin,
            Op: CheckOperator.Eq or CheckOperator.Ne or CheckOperator.In or CheckOperator.NotIn,
        } a && PolicyExpected.Unlimited(a.Expected)),
        // Kunden-Baselines: Unter ValidCommunities (SNMP) schwärzt der Leser Namen und Texte, ein einzelner Wert ist nicht prüfbar
        new("1.1.0", c => c is RegistryCheck r && Secrets.IsSnmpCommunitiesKey(r.Key)),
        new("1.1.0", c => c is RegistryEffectiveCheck e && e.Sources.Any(s => Secrets.IsSnmpCommunitiesKey(s.Key))),
    ]);

    public IReadOnlyList<EngineChange> Changes { get; } = changes;

    /// <summary>
    /// Neueste Änderung an der Prüfung einer Regel nach der Version <paramref name="packed"/>, die sie ausgewertet hat;
    /// null, wenn es keine gibt, bei der laufenden Version selbst und bei einer Versionsangabe, die keine ist.
    /// </summary>
    public EngineChange? Since(string packed, string engine, CheckSpec? check)
    {
        if (check is null || packed == engine || Parse(packed) is not { } from) return null;
        return Changes.Where(c => IsBefore(from, Parse(c.Version)!.Value) && CatalogueValidator.Flatten(check).Any(c.Affects))
            .MaxBy(c => Parse(c.Version)!.Value.Core);
    }

    /// <summary>Eine Vorabversion (1.1.0-ci.7) liegt vor ihrer Version, wie in SemVer.</summary>
    private static bool IsBefore((Version Core, bool Preview) a, (Version Core, bool Preview) b) =>
        a.Core < b.Core || (a.Core == b.Core && a.Preview && !b.Preview);

    private static (Version Core, bool Preview)? Parse(string version)
    {
        var m = VersionPattern().Match(version);
        if (!m.Success) return null;
        int N(int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);
        return (new Version(N(1), N(2), N(3)), m.Groups[4].Success);
    }

    [GeneratedRegex(@"^(\d{1,5})\.(\d{1,5})\.(\d{1,5})(-[0-9A-Za-z.-]{1,64})?$")]
    private static partial Regex VersionPattern();
}
