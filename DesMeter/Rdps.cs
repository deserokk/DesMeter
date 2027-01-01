using System;
using System.Collections.Generic;

namespace DesMeter;

internal sealed class RdpsSummary
{
    public double RawDamage;
    public double BuffsGiven;
    public double BuffsReceived;
    public double RdpsDamage => this.RawDamage - this.BuffsReceived + this.BuffsGiven;

    public readonly Dictionary<string, double> ByBuffGiven = new(StringComparer.Ordinal);

    public readonly Dictionary<string, double> ByTargetGiven = new(StringComparer.Ordinal);
}

internal readonly record struct BuffSpec(
    string Name,
    double FlatPct,
    double CritPct,
    double DirectHitPct,
    bool OnTarget,
    bool UseParamPct = false);

internal readonly record struct ActiveBuff(
    string Source,
    string Name,
    double FlatPct,
    double CritPct,
    double DirectHitPct);

internal static class RdpsBuffs
{

    internal static readonly Dictionary<string, BuffSpec> ByStatusId = new(StringComparer.OrdinalIgnoreCase)
    {

        ["756"] = new("Divination",        0.06, 0.00, 0.00, OnTarget: false),
        ["75A"] = new("The Balance",       0.06, 0.00, 0.00, OnTarget: false, UseParamPct: true),
        ["F2F"] = new("The Spear",         0.06, 0.00, 0.00, OnTarget: false, UseParamPct: true),

        ["8A9"] = new("Mage's Ballad",         0.01, 0.00, 0.00, OnTarget: false),
        ["8A8"] = new("The Wanderer's Minuet", 0.00, 0.02, 0.00, OnTarget: false),
        ["8AA"] = new("Army's Paeon",          0.00, 0.00, 0.03, OnTarget: false),
        ["8D"]  = new("Battle Voice",          0.00, 0.00, 0.20, OnTarget: false),
        ["B94"] = new("Radiant Finale",        0.06, 0.00, 0.00, OnTarget: false, UseParamPct: true),

        ["839"] = new("Standard Finish",  0.05, 0.00, 0.00, OnTarget: false, UseParamPct: true),
        ["71E"] = new("Technical Finish", 0.05, 0.00, 0.00, OnTarget: false, UseParamPct: true),
        ["721"] = new("Devilment",        0.00, 0.20, 0.20, OnTarget: false),

        ["312"] = new("Battle Litany", 0.00, 0.10, 0.00, OnTarget: false),
        ["5AE"] = new("Left Eye",      0.05, 0.00, 0.00, OnTarget: false),

        ["4A1"] = new("Brotherhood", 0.05, 0.00, 0.00, OnTarget: false),

        ["F09"] = new("Dokumori",         0.05, 0.00, 0.00, OnTarget: true),
        ["27E"] = new("Vulnerability Up", 0.05, 0.00, 0.00, OnTarget: true),

        ["E65"] = new("Starry Muse", 0.05, 0.00, 0.00, OnTarget: false),

        ["A27"] = new("Arcane Circle", 0.03, 0.00, 0.00, OnTarget: false),

        ["511"] = new("Embolden", 0.05, 0.00, 0.00, OnTarget: false),

        ["4C5"] = new("Chain Stratagem", 0.00, 0.10, 0.00, OnTarget: true),

        ["A8F"] = new("Searing Light", 0.05, 0.00, 0.00, OnTarget: false),

        ["6B5"] = new("Off-Guard",      0.05, 0.00, 0.00, OnTarget: true),
        ["6B9"] = new("Peculiar Light", 0.05, 0.00, 0.00, OnTarget: true),
    };

    internal static readonly HashSet<string> GuaranteedCritActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Inner Chaos", "Chaotic Cyclone", "Primal Rend", "Primal Ruination",
        "Bootshine", "Leaping Opo", "Shadow of the Destroyer",
        "Assassinate", "Midare Setsugekka", "Kaeshi: Setsugekka",
        "Tendo Setsugekka", "Tendo Kaeshi Setsugekka", "Ogi Namikiri", "Kaeshi: Namikiri",
        "Full Metal Field", "Starfall Dance", "Communio", "Perfectio",
    };

    internal static readonly HashSet<string> GuaranteedDhActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Inner Chaos", "Chaotic Cyclone", "Primal Rend", "Primal Ruination",
        "Full Metal Field", "Starfall Dance",
    };

    internal static readonly HashSet<string> GuaranteedCritSelfStatus = new(StringComparer.OrdinalIgnoreCase)
    {
        "353",
        "D9",
        "499",
        "56",
    };

    internal static readonly HashSet<string> GuaranteedDhSelfStatus = new(StringComparer.OrdinalIgnoreCase)
    {
        "353",
        "499",
        "56",
    };

    internal static double ResolveFlatPct(BuffSpec spec, string paramHex)
    {
        if (!spec.UseParamPct || string.IsNullOrEmpty(paramHex)) return spec.FlatPct;

        if (uint.TryParse(paramHex, System.Globalization.NumberStyles.HexNumber,
                          System.Globalization.CultureInfo.InvariantCulture, out var raw))
        {
            var pct = raw & 0xFF;
            if (pct is >= 1 and <= 20) return pct / 100.0;
        }

        return spec.FlatPct;
    }
}

internal sealed class RdpsCalculator
{
    private readonly record struct HitRecord(
        string Attacker,
        double Amount,
        bool Crit,
        bool DirectHit,
        bool GuaranteedCrit,
        bool GuaranteedDh,
        List<ActiveBuff>? ExternalBuffs);

    private readonly record struct DotTickRecord(
        string Attacker,
        double Amount,
        List<ActiveBuff>? ExternalBuffs);

    private readonly List<HitRecord> hits = new();
    private readonly List<DotTickRecord> dotTicks = new();

    private readonly Dictionary<string, (int Swings, int Crits, int Dhs)> unbuffedStats = new(StringComparer.Ordinal);

    internal void RecordHit(
        string attacker, double amount, bool crit, bool directHit,
        bool guaranteedCrit, bool guaranteedDh, List<ActiveBuff>? externalBuffs)
    {
        if (amount <= 0) return;

        this.hits.Add(new HitRecord(attacker, amount, crit, directHit, guaranteedCrit, guaranteedDh, externalBuffs));

        if (!guaranteedCrit && !guaranteedDh)
        {
            var hasCritBuff = false;
            var hasDhBuff = false;
            if (externalBuffs is not null)
            {
                foreach (var b in externalBuffs)
                {
                    if (b.CritPct > 0) hasCritBuff = true;
                    if (b.DirectHitPct > 0) hasDhBuff = true;
                }
            }

            if (!hasCritBuff && !hasDhBuff)
            {
                var st = this.unbuffedStats.GetValueOrDefault(attacker);
                this.unbuffedStats[attacker] = (st.Swings + 1, st.Crits + (crit ? 1 : 0), st.Dhs + (directHit ? 1 : 0));
            }
        }
    }

    internal void RecordDotTick(string attacker, double amount, List<ActiveBuff>? externalBuffs)
    {
        if (amount <= 0 || externalBuffs is not { Count: > 0 }) return;
        this.dotTicks.Add(new DotTickRecord(attacker, amount, externalBuffs));
    }

    internal Dictionary<string, RdpsSummary> Compute(Dictionary<string, List<AbilityLine>> damageTables)
    {
        var summaries = new Dictionary<string, RdpsSummary>(StringComparer.Ordinal);

        RdpsSummary Get(string player)
        {
            if (!summaries.TryGetValue(player, out var s))
                summaries[player] = s = new RdpsSummary();
            return s;
        }

        foreach (var (player, lines) in damageTables)
        {
            var s = Get(player);
            foreach (var l in lines) s.RawDamage += l.Amount;
        }

        var baseCrit = new Dictionary<string, double>(StringComparer.Ordinal);
        var baseDh = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (player, st) in this.unbuffedStats)
        {
            baseCrit[player] = st.Swings >= 10 ? Math.Clamp((double)st.Crits / st.Swings, 0.05, 0.42) : 0.20;
            baseDh[player] = st.Swings >= 10 ? Math.Clamp((double)st.Dhs / st.Swings, 0.00, 0.45) : 0.15;
        }

        foreach (var hit in this.hits)
        {
            if (hit.ExternalBuffs is not { Count: > 0 } buffs) continue;

            var attackerSummary = Get(hit.Attacker);
            var cu = baseCrit.GetValueOrDefault(hit.Attacker, 0.20);
            var du = baseDh.GetValueOrDefault(hit.Attacker, 0.15);
            var mc = Math.Max(1.40, cu + 1.35);
            const double md = 1.25;

            var flatMult = 1.0;
            var sumFlatLog = 0.0;
            var sumAutoCrit = 0.0;
            var sumAutoDh = 0.0;
            var sumDc = 0.0;
            var sumDd = 0.0;

            foreach (var b in buffs)
            {
                if (b.FlatPct > 0)
                {
                    var factor = 1.0 + b.FlatPct;
                    flatMult *= factor;
                    sumFlatLog += Math.Log(factor);
                }

                if (b.CritPct > 0)
                {
                    if (hit.GuaranteedCrit) sumAutoCrit += b.CritPct;
                    else if (hit.Crit) sumDc += b.CritPct;
                }

                if (b.DirectHitPct > 0)
                {
                    if (hit.GuaranteedDh) sumAutoDh += b.DirectHitPct;
                    else if (hit.DirectHit) sumDd += b.DirectHitPct;
                }
            }

            var autoCritMult = sumAutoCrit > 0 ? 1.0 + (sumAutoCrit * (mc - 1.0)) : 1.0;
            var autoDhMult = sumAutoDh > 0 ? 1.0 + (sumAutoDh * 0.25) : 1.0;
            var autoCritLog = autoCritMult > 1.0 ? Math.Log(autoCritMult) : 0.0;
            var autoDhLog = autoDhMult > 1.0 ? Math.Log(autoDhMult) : 0.0;

            var effFlatMult = flatMult * autoCritMult * autoDhMult;
            var effFlatLog = sumFlatLog + autoCritLog + autoDhLog;

            var pCrit = sumDc > 0 ? sumDc / Math.Min(1.0, cu + sumDc) : 0.0;
            var pDh = sumDd > 0 ? sumDd / Math.Min(1.0, du + sumDd) : 0.0;
            var logMc = Math.Log(mc);
            var logMd = Math.Log(md);

            void AllocatePortion(double portionDamage, bool includeCrit, bool includeDh)
            {
                if (portionDamage <= 0) return;

                var mult = effFlatMult * (includeCrit ? mc : 1.0) * (includeDh ? md : 1.0);
                if (mult <= 1.0000001) return;

                var totalLog = effFlatLog + (includeCrit ? logMc : 0.0) + (includeDh ? logMd : 0.0);
                if (totalLog <= 0) return;

                var extra = portionDamage * (1.0 - (1.0 / mult));

                if (sumFlatLog > 0)
                {
                    foreach (var b in buffs)
                    {
                        if (b.FlatPct <= 0) continue;
                        var share = extra * (Math.Log(1.0 + b.FlatPct) / totalLog);
                        Transfer(attackerSummary, Get(b.Source), hit.Attacker, b.Name, share);
                    }
                }

                if (autoCritLog > 0 && sumAutoCrit > 0)
                {
                    var pool = extra * (autoCritLog / totalLog);
                    foreach (var b in buffs)
                    {
                        if (b.CritPct <= 0) continue;
                        Transfer(attackerSummary, Get(b.Source), hit.Attacker, b.Name, pool * (b.CritPct / sumAutoCrit));
                    }
                }

                if (autoDhLog > 0 && sumAutoDh > 0)
                {
                    var pool = extra * (autoDhLog / totalLog);
                    foreach (var b in buffs)
                    {
                        if (b.DirectHitPct <= 0) continue;
                        Transfer(attackerSummary, Get(b.Source), hit.Attacker, b.Name, pool * (b.DirectHitPct / sumAutoDh));
                    }
                }

                if (includeCrit && sumDc > 0)
                {
                    var pool = extra * (logMc / totalLog);
                    foreach (var b in buffs)
                    {
                        if (b.CritPct <= 0) continue;
                        Transfer(attackerSummary, Get(b.Source), hit.Attacker, b.Name, pool * (b.CritPct / sumDc));
                    }
                }

                if (includeDh && sumDd > 0)
                {
                    var pool = extra * (logMd / totalLog);
                    foreach (var b in buffs)
                    {
                        if (b.DirectHitPct <= 0) continue;
                        Transfer(attackerSummary, Get(b.Source), hit.Attacker, b.Name, pool * (b.DirectHitPct / sumDd));
                    }
                }
            }

            var w0 = (1.0 - pCrit) * (1.0 - pDh);
            var w1 = pCrit * (1.0 - pDh);
            var w2 = (1.0 - pCrit) * pDh;
            var w3 = pCrit * pDh;

            if (w0 > 0) AllocatePortion(hit.Amount * w0, includeCrit: false, includeDh: false);
            if (w1 > 0) AllocatePortion(hit.Amount * w1, includeCrit: true, includeDh: false);
            if (w2 > 0) AllocatePortion(hit.Amount * w2, includeCrit: false, includeDh: true);
            if (w3 > 0) AllocatePortion(hit.Amount * w3, includeCrit: true, includeDh: true);
        }

        foreach (var tick in this.dotTicks)
        {
            if (tick.ExternalBuffs is not { Count: > 0 } buffs) continue;

            var attackerSummary = Get(tick.Attacker);

            var flatMult = 1.0;
            var sumFlatLog = 0.0;
            var sumDc = 0.0;
            var sumDd = 0.0;
            foreach (var b in buffs)
            {
                if (b.FlatPct > 0)
                {
                    var factor = 1.0 + b.FlatPct;
                    flatMult *= factor;
                    sumFlatLog += Math.Log(factor);
                }
                sumDc += b.CritPct;
                sumDd += b.DirectHitPct;
            }

            var cu = baseCrit.GetValueOrDefault(tick.Attacker, 0.20);
            var du = baseDh.GetValueOrDefault(tick.Attacker, 0.15);
            var critMult = Math.Max(1.40, cu + 1.35);

            var cb = Math.Min(1.0, cu + sumDc);
            var db = Math.Min(1.0, du + sumDd);

            var critFactor = sumDc > 0 ? (1.0 + (critMult - 1.0) * cb) / (1.0 + (critMult - 1.0) * cu) : 1.0;
            var dhFactor = sumDd > 0 ? (1.0 + 0.25 * db) / (1.0 + 0.25 * du) : 1.0;

            var combined = flatMult * critFactor * dhFactor;
            if (combined <= 1.0000001) continue;

            var logCrit = critFactor > 1.0 ? Math.Log(critFactor) : 0.0;
            var logDh = dhFactor > 1.0 ? Math.Log(dhFactor) : 0.0;
            var totalLog = sumFlatLog + logCrit + logDh;
            if (totalLog <= 0) continue;

            var totalBonus = tick.Amount * (1.0 - (1.0 / combined));

            if (sumFlatLog > 0)
            {
                foreach (var b in buffs)
                {
                    if (b.FlatPct <= 0) continue;
                    Transfer(attackerSummary, Get(b.Source), tick.Attacker, b.Name, totalBonus * (Math.Log(1.0 + b.FlatPct) / totalLog));
                }
            }

            if (sumDc > 0 && logCrit > 0)
            {
                var critCredit = totalBonus * (logCrit / totalLog);
                foreach (var b in buffs)
                {
                    if (b.CritPct <= 0) continue;
                    Transfer(attackerSummary, Get(b.Source), tick.Attacker, b.Name, critCredit * (b.CritPct / sumDc));
                }
            }

            if (sumDd > 0 && logDh > 0)
            {
                var dhCredit = totalBonus * (logDh / totalLog);
                foreach (var b in buffs)
                {
                    if (b.DirectHitPct <= 0) continue;
                    Transfer(attackerSummary, Get(b.Source), tick.Attacker, b.Name, dhCredit * (b.DirectHitPct / sumDd));
                }
            }
        }

        return summaries;
    }

    private static void Transfer(RdpsSummary receiver, RdpsSummary giver, string receiverName, string buffName, double amount)
    {
        if (amount <= 0) return;

        receiver.BuffsReceived += amount;
        giver.BuffsGiven += amount;

        giver.ByBuffGiven[buffName] = giver.ByBuffGiven.GetValueOrDefault(buffName) + amount;
        giver.ByTargetGiven[receiverName] = giver.ByTargetGiven.GetValueOrDefault(receiverName) + amount;
    }
}
