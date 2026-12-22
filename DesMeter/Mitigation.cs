using System;
using System.Collections.Generic;

namespace DesMeter;

internal enum DamageKind
{
    Unknown,
    Physical,
    Magical,
    Darkness,
}

internal readonly record struct MitSpec(
    string Name,
    double PhysPct,
    double MagPct,
    bool OnEnemy);

internal readonly record struct ActiveMit(
    string Source,
    string Name,
    double PhysPct,
    double MagPct);

internal static class MitBuffs
{

    internal static readonly Dictionary<string, MitSpec> ByStatusId = new(StringComparer.OrdinalIgnoreCase)
    {

        ["4A7"] = new("Rampart",  0.20, 0.20, OnEnemy: false),
        ["4A9"] = new("Reprisal", 0.10, 0.10, OnEnemy: true),
        ["4AB"] = new("Feint",    0.10, 0.05, OnEnemy: true),
        ["4B3"] = new("Addle",    0.05, 0.10, OnEnemy: true),

        ["4A"]  = new("Sentinel",         0.30, 0.30, OnEnemy: false),
        ["EF5"] = new("Guardian",         0.40, 0.40, OnEnemy: false),
        ["740"] = new("Sheltron",         0.15, 0.15, OnEnemy: false),
        ["A72"] = new("Holy Sheltron",    0.15, 0.15, OnEnemy: false),
        ["A73"] = new("Knight's Resolve", 0.15, 0.15, OnEnemy: false),
        ["496"] = new("Intervention",     0.10, 0.10, OnEnemy: false),
        ["498"] = new("Passage of Arms",  0.15, 0.15, OnEnemy: false),

        ["59"]  = new("Vengeance",     0.30, 0.30, OnEnemy: false),
        ["EF8"] = new("Damnation",     0.40, 0.40, OnEnemy: false),
        ["2DF"] = new("Raw Intuition", 0.10, 0.10, OnEnemy: false),
        ["A76"] = new("Bloodwhetting", 0.10, 0.10, OnEnemy: false),
        ["A77"] = new("Stem the Flow", 0.10, 0.10, OnEnemy: false),
        ["742"] = new("Nascent Glint", 0.10, 0.10, OnEnemy: false),

        ["2EB"] = new("Shadow Wall",     0.30, 0.30, OnEnemy: false),
        ["EFB"] = new("Shadowed Vigil",  0.40, 0.40, OnEnemy: false),
        ["2EA"] = new("Dark Mind",       0.10, 0.20, OnEnemy: false),
        ["766"] = new("Dark Missionary", 0.05, 0.10, OnEnemy: false),
        ["A7A"] = new("Oblation",        0.10, 0.10, OnEnemy: false),

        ["72A"] = new("Nebula",              0.30, 0.30, OnEnemy: false),
        ["EFE"] = new("Great Nebula",        0.40, 0.40, OnEnemy: false),
        ["728"] = new("Camouflage",          0.10, 0.10, OnEnemy: false),
        ["72F"] = new("Heart of Light",      0.05, 0.10, OnEnemy: false),
        ["730"] = new("Heart of Stone",      0.15, 0.15, OnEnemy: false),
        ["A7B"] = new("Heart of Corundum",   0.15, 0.15, OnEnemy: false),
        ["A7C"] = new("Clarity of Corundum", 0.15, 0.15, OnEnemy: false),

        ["78E"] = new("Troubadour",   0.15, 0.15, OnEnemy: false),
        ["79F"] = new("Tactician",    0.15, 0.15, OnEnemy: false),
        ["722"] = new("Shield Samba", 0.15, 0.15, OnEnemy: false),
        ["35C"] = new("Dismantle",    0.10, 0.10, OnEnemy: true),

        ["49B"] = new("Riddle of Earth", 0.20, 0.20, OnEnemy: false),
        ["4D0"] = new("Third Eye",       0.10, 0.10, OnEnemy: false),
        ["F0C"] = new("Tengentsu",       0.10, 0.10, OnEnemy: false),
        ["A93"] = new("Magick Barrier",  0.00, 0.10, OnEnemy: false),

        ["751"] = new("Temperance", 0.10, 0.10, OnEnemy: false),
        ["A94"] = new("Aquaveil",   0.15, 0.15, OnEnemy: false),

        ["12B"] = new("Sacred Soil",           0.10, 0.10, OnEnemy: false),
        ["A98"] = new("Expedience",            0.10, 0.10, OnEnemy: false),
        ["13D"] = new("Fey Illumination",      0.00, 0.05, OnEnemy: false),
        ["753"] = new("Seraphic Illumination", 0.00, 0.05, OnEnemy: false),

        ["351"] = new("Collective Unconscious", 0.10, 0.10, OnEnemy: false),
        ["A9D"] = new("Exaltation",             0.10, 0.10, OnEnemy: false),
        ["F38"] = new("Sun Sign",               0.10, 0.10, OnEnemy: false),
        ["F30"] = new("The Bole",               0.10, 0.10, OnEnemy: false),

        ["A3A"] = new("Kerachole",  0.10, 0.10, OnEnemy: false),
        ["A3B"] = new("Taurochole", 0.10, 0.10, OnEnemy: false),
        ["BBB"] = new("Holos",      0.10, 0.10, OnEnemy: false),

        ["6B7"] = new("Mighty Guard",  0.40, 0.40, OnEnemy: false),
        ["6BA"] = new("Diamondback",   0.90, 0.90, OnEnemy: false),
        ["847"] = new("Cactguard",     0.15, 0.15, OnEnemy: false),
        ["9C0"] = new("Chelonian Gate",0.20, 0.20, OnEnemy: false),
        ["9C4"] = new("Dragon Force",  0.40, 0.40, OnEnemy: false),
        ["6B3"] = new("Bad Breath",    0.10, 0.10, OnEnemy: true),
        ["843"] = new("Magic Hammer",  0.10, 0.10, OnEnemy: true),
        ["E3A"] = new("Candy Cane",    0.10, 0.10, OnEnemy: true),
    };

    internal static string? ActionToMitName(string actionName)
    {
        if (string.IsNullOrEmpty(actionName)) return null;
        if (ActionNames.TryGetValue(actionName, out var canonical)) return canonical;
        return null;
    }

    private static readonly Dictionary<string, string> ActionNames = BuildActionNames();

    private static Dictionary<string, string> BuildActionNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in ByStatusId.Values)
            map[spec.Name] = spec.Name;

        map["Expedient"] = "Expedience";
        map["Dismantle"] = "Dismantle";
        map["The Bole"] = "The Bole";
        map["Collective Unconscious"] = "Collective Unconscious";
        return map;
    }

    internal static double EffectivePct(ActiveMit m, DamageKind kind) => kind switch
    {
        DamageKind.Darkness => 0.0,
        DamageKind.Physical => m.PhysPct,
        DamageKind.Magical => m.MagPct,
        _ => (m.PhysPct + m.MagPct) * 0.5,
    };

    internal static void CreditHit(
        double postMitDamage,
        DamageKind kind,
        List<ActiveMit>? active,
        Action<string, string, double> credit)
    {
        if (postMitDamage <= 0 || kind == DamageKind.Darkness || active is not { Count: > 0 }) return;

        var surviving = 1.0;
        var sumWeight = 0.0;

        foreach (var m in active)
        {
            var pct = EffectivePct(m, kind);
            if (pct is <= 0.0 or >= 0.99) continue;
            surviving *= (1.0 - pct);
            sumWeight += -Math.Log(1.0 - pct);
        }

        if (surviving >= 0.9999 || sumWeight <= 0) return;

        var totalPrevented = postMitDamage * ((1.0 / surviving) - 1.0);
        if (totalPrevented <= 0) return;

        foreach (var m in active)
        {
            var pct = EffectivePct(m, kind);
            if (pct is <= 0.0 or >= 0.99) continue;
            var share = totalPrevented * (-Math.Log(1.0 - pct) / sumWeight);
            credit(m.Source, m.Name, share);
        }
    }
}
