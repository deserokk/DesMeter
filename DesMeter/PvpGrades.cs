using System;
using System.Collections.Generic;
using System.Numerics;

namespace DesMeter;

internal readonly record struct PvpGradeResult(string Letter, double Score, Vector4 Colour, string Tooltip);

internal static class PvpGrades
{
    private readonly record struct Baseline(
        double DmgPerMin,
        double HealPerMin,
        double TakenPerMin,
        double KillsPerMin,
        double DeathsPerMin,
        double AssistsPerMin);

    private static readonly Dictionary<string, Baseline> Frontline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AST"] = new(38_539,  73_000, 44_310, 0.09, 0.21, 1.79),
        ["BLM"] = new(52_390,  29_403, 42_916, 0.18, 0.22, 1.35),
        ["BRD"] = new(48_911,  28_665, 43_865, 0.22, 0.20, 1.69),
        ["DNC"] = new(41_130,  36_249, 54_799, 0.16, 0.30, 1.45),
        ["DRG"] = new(54_030,  42_891, 57_501, 0.24, 0.25, 1.29),
        ["DRK"] = new(36_128,  62_000, 74_809, 0.09, 0.36, 1.25),
        ["GNB"] = new(85_661,  59_966, 70_873, 0.27, 0.29, 1.65),
        ["MCH"] = new(56_760,  26_771, 45_615, 0.27, 0.23, 1.16),
        ["MNK"] = new(53_704,  44_242, 56_108, 0.34, 0.19, 1.36),
        ["NIN"] = new(64_240,  39_462, 52_714, 0.40, 0.20, 1.35),
        ["PCT"] = new(38_237,  39_809, 39_476, 0.10, 0.21, 1.23),
        ["PLD"] = new(49_470,  57_842, 66_032, 0.16, 0.26, 1.37),
        ["RDM"] = new(49_411,  41_382, 46_873, 0.15, 0.24, 1.33),
        ["RPR"] = new(45_906,  56_554, 59_313, 0.21, 0.22, 1.30),
        ["SAM"] = new(53_471,  54_501, 65_452, 0.31, 0.29, 1.23),
        ["SCH"] = new(48_889,  48_818, 38_357, 0.08, 0.16, 1.84),
        ["SGE"] = new(49_696,  51_538, 40_571, 0.14, 0.20, 1.65),
        ["SMN"] = new(70_822,  32_513, 44_801, 0.21, 0.20, 1.55),
        ["VPR"] = new(51_094,  47_668, 65_356, 0.20, 0.30, 1.19),
        ["WAR"] = new(30_135,  51_463, 64_154, 0.09, 0.33, 1.09),
        ["WHM"] = new(44_046, 101_846, 48_292, 0.14, 0.22, 1.67),
    };

    private static readonly Dictionary<string, Baseline> Crystalline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AST"] = new( 69_377, 150_749, 110_055, 0.00, 0.56, 1.19),
        ["BLM"] = new(127_021,  65_625,  96_179, 0.36, 0.47, 0.99),
        ["BRD"] = new(104_765,  60_000,  94_825, 0.37, 0.49, 1.49),
        ["DNC"] = new(103_863,  85_189, 115_154, 0.37, 0.58, 1.16),
        ["DRG"] = new(129_093,  77_410, 120_394, 0.44, 0.49, 1.00),
        ["DRK"] = new( 99_925, 101_774, 144_411, 0.20, 0.52, 0.80),
        ["GNB"] = new(139_450,  92_575, 138_867, 0.41, 0.40, 1.14),
        ["MCH"] = new(146_262,  66_100, 109_541, 0.53, 0.40, 0.85),
        ["MNK"] = new(116_224,  82_263, 136_573, 0.56, 0.39, 1.08),
        ["NIN"] = new( 78_011,  64_545, 113_706, 0.37, 0.57, 0.86),
        ["PCT"] = new( 94_281,  66_804,  84_144, 0.19, 0.39, 1.11),
        ["PLD"] = new( 97_352, 109_934, 141_141, 0.19, 0.36, 1.12),
        ["RDM"] = new( 95_668,  76_651, 111_228, 0.21, 0.48, 1.17),
        ["RPR"] = new(102_197, 136_207, 139_689, 0.37, 0.51, 0.95),
        ["SAM"] = new(124_409, 111_040, 144_142, 0.54, 0.45, 0.97),
        ["SCH"] = new( 61_487, 107_912, 100_784, 0.07, 0.38, 1.49),
        ["SGE"] = new(142_102,  79_343,  94_448, 0.52, 0.20, 1.53),
        ["SMN"] = new(142_399,  78_389,  99_640, 0.54, 0.37, 1.26),
        ["VPR"] = new(116_000,  98_546, 137_981, 0.43, 0.60, 0.72),
        ["WAR"] = new( 91_101, 107_057, 131_234, 0.37, 0.50, 1.35),
        ["WHM"] = new(102_146, 178_391, 104_278, 0.25, 0.36, 1.43),
    };

    private static readonly Baseline FrontlineFallback = new(50_000, 45_000, 52_000, 0.20, 0.24, 1.40);
    private static readonly Baseline CrystallineFallback = new(110_000, 90_000, 115_000, 0.35, 0.45, 1.10);

    internal static PvpGradeResult Evaluate(PvpScoreboardRow row, int teamMode, int durationSeconds)
    {
        var isFrontline = teamMode == 18;
        var table = isFrontline ? Frontline : Crystalline;
        if (!table.TryGetValue(row.Job, out var b))
            b = isFrontline ? FrontlineFallback : CrystallineFallback;

        var mins = Math.Max(0.5, durationSeconds / 60.0);
        var dmgRate = row.DamageDealt / mins;
        var healRate = row.HpRestored / mins;
        var takenRate = row.DamageTaken / mins;
        var killRate = row.Kills / mins;
        var deathRate = row.Deaths / mins;
        var assistRate = row.Assists / mins;

        var dmg = Math.Clamp(dmgRate / Math.Max(1.0, b.DmgPerMin), 0.0, 2.5);
        var heal = Math.Clamp(healRate / Math.Max(1.0, b.HealPerMin), 0.0, 2.5);
        var taken = Math.Clamp(takenRate / Math.Max(1.0, b.TakenPerMin), 0.0, 2.2);
        var kills = Math.Clamp((killRate + 0.05) / (b.KillsPerMin + 0.05), 0.0, 2.5);
        var assists = Math.Clamp((assistRate + 0.15) / (b.AssistsPerMin + 0.15), 0.0, 2.5);
        var surv = Math.Clamp((b.DeathsPerMin + 0.15) / (deathRate + 0.15), 0.35, 1.80);

        double score;
        string breakdown;
        var jobLabel = string.IsNullOrEmpty(row.Job) ? "job" : row.Job;
        var modeLabel = isFrontline ? "Frontline" : "CC";

        switch (row.Job.ToUpperInvariant())
        {
            case "DRK":
            case "GNB":
            case "PLD":
            case "WAR":
                score = 0.35 * dmg + 0.15 * taken + 0.15 * heal + 0.15 * assists + 0.20 * surv;
                breakdown = $"Dmg {dmg:0.00}x  ·  Taken {taken:0.00}x  ·  Heal {heal:0.00}x  ·  Assists {assists:0.00}x  ·  Survival {surv:0.00}x";
                break;

            case "AST":
            case "SCH":
            case "SGE":
            case "WHM":
                score = 0.40 * heal + 0.20 * dmg + 0.20 * assists + 0.20 * surv;
                breakdown = $"Heal {heal:0.00}x  ·  Dmg {dmg:0.00}x  ·  Assists {assists:0.00}x  ·  Survival {surv:0.00}x";
                break;

            default:
                score = 0.45 * dmg + 0.20 * kills + 0.15 * assists + 0.20 * surv;
                breakdown = $"Dmg {dmg:0.00}x  ·  Kills {kills:0.00}x  ·  Assists {assists:0.00}x  ·  Survival {surv:0.00}x";
                break;
        }

        var (letter, colour) = score switch
        {
            >= 1.58 => ("S+", new Vector4(1.00f, 0.82f, 0.25f, 1f)),
            >= 1.35 => ("S",  new Vector4(0.98f, 0.62f, 0.24f, 1f)),
            >= 1.18 => ("A+", new Vector4(0.84f, 0.45f, 0.96f, 1f)),
            >= 1.05 => ("A",  new Vector4(0.32f, 0.78f, 0.98f, 1f)),
            >= 0.80 => ("B",  new Vector4(0.35f, 0.85f, 0.52f, 1f)),
            >= 0.55 => ("C",  new Vector4(0.68f, 0.72f, 0.78f, 1f)),
            _       => ("F",  new Vector4(0.88f, 0.34f, 0.34f, 1f)),
        };

        var tip = $"Grade {letter} ({score:0.00}x vs {jobLabel} {modeLabel} avg)\n{breakdown}";
        return new PvpGradeResult(letter, score, colour, tip);
    }
}
