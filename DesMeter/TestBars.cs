using System;
using System.Collections.Generic;
using System.Linq;

namespace DesMeter;

internal static class TestBars
{
    internal static bool Active;

    private static Snapshot? cached;

    internal static Snapshot Sample()
    {
        if (cached is not null) return cached;

        const int secs = 420;
        var raw = new (string Name, string Job, double Dmg, double RdpsDmg, double Heal, double OhPct, double Taken, int Deaths, bool Self)[]
        {
            ("Pictomancer",  "PCT", 13_450_000, 13_100_000,    280_000, 18, 1_120_000, 0, false),
            ("Viper",        "VPR", 12_980_000, 12_450_000,    120_000, 12, 1_050_000, 0, false),
            ("Samurai",      "SAM", 12_710_000, 12_300_000,    180_000, 14, 1_180_000, 0, false),
            ("Black Mage",   "BLM", 12_540_000, 12_190_000,     90_000, 10, 1_090_000, 0, false),
            ("Monk",         "MNK", 12_120_000, 12_480_000,    240_000, 22, 1_150_000, 0, false),
            ("Reaper",       "RPR", 11_860_000, 12_090_000,    260_000, 19, 1_100_000, 0, false),
            ("Dragoon",      "DRG", 11_640_000, 12_180_000,    140_000, 15, 1_140_000, 0, false),
            ("Ninja",        "NIN", 11_490_000, 12_310_000,    110_000, 12, 1_080_000, 1, false),
            ("Machinist",    "MCH", 11_180_000, 10_940_000,    160_000, 16,   990_000, 0, false),
            ("Summoner",     "SMN", 10_920_000, 11_210_000,    520_000, 25, 1_020_000, 0, false),
            ("Red Mage",     "RDM", 10_760_000, 11_140_000,    610_000, 28, 1_060_000, 0, false),
            ("Dancer",       "DNC", 10_620_000, 12_840_000,    640_000, 26,   980_000, 0, false),
            ("Bard",         "BRD", 10_340_000, 12_210_000,    310_000, 20,   940_000, 1, false),
            ("YOU",          "GNB",  9_850_000,  9_620_000,  1_420_000, 31, 3_640_000, 0, true),
            ("Dark Knight",  "DRK",  9_640_000,  9_410_000,  1_150_000, 24, 3_520_000, 0, false),
            ("Warrior",      "WAR",  9_410_000,  9_180_000,  2_850_000, 38, 3_480_000, 0, false),
            ("Paladin",      "PLD",  9_180_000,  8_990_000,  1_980_000, 33, 3_410_000, 0, false),
            ("Sage",         "SGE",  5_920_000,  5_810_000,  6_420_000, 29, 1_080_000, 0, false),
            ("Scholar",      "SCH",  5_780_000,  6_490_000,  6_840_000, 34, 1_110_000, 0, false),
            ("White Mage",   "WHM",  5_640_000,  5_530_000,  7_890_000, 44, 1_190_000, 2, false),
            ("Astrologian",  "AST",  5_310_000,  6_820_000,  7_420_000, 41, 1_140_000, 0, false),
            ("Pictomancer 2","PCT",  9_120_000,  8_910_000,    190_000, 17, 1_260_000, 2, false),
            ("Reaper 2",     "RPR",  8_640_000,  8_450_000,    210_000, 21, 1_310_000, 3, false),
            ("Scholar 2",    "SCH",  4_890_000,  5_410_000,  5_920_000, 37, 1_240_000, 1, false),
        };

        var totalDmg = raw.Sum(x => x.Dmg);
        var totalHeal = raw.Sum(x => x.Heal);
        var rows = new List<MeterRow>(raw.Length);
        var rdpsRows = new List<MeterRow>(raw.Length);

        foreach (var r in raw)
        {
            var row = new MeterRow(
                r.Name, r.Job,
                r.Dmg / secs, r.Dmg, r.Dmg / totalDmg * 100.0,
                r.Heal / secs, r.Heal, r.Heal / totalHeal * 100.0,
                r.Deaths, r.Self)
            {
                CritPct = 28.4,
                DirectHitPct = 19.2,
                OverHealPct = r.OhPct,
                DamageTaken = r.Taken,
                HealsTaken = r.Taken * 1.15,
                MaxHit = "Double Down-142500",
                RdpsDamage = r.RdpsDmg,
                Rdps = r.RdpsDmg / secs,
            };
            rows.Add(row);
            rdpsRows.Add(row);
        }

        cached = new Snapshot
        {
            Title = "Test Encounter",
            Zone = "Preview Mode (24)",
            Duration = "07:00",
            DurationSeconds = secs,
            TotalDamage = totalDmg,
            RaidDps = totalDmg / secs,
            RaidHps = totalHeal / secs,
            MaxDamage = rows.Max(r => r.Damage),
            MaxHealed = rows.Max(r => r.Healed),
            Rows = rows,
            RdpsRows = rdpsRows,
            RdpsReady = true,
        };
        return cached;
    }
}
