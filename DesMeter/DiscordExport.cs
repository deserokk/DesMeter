using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DesMeter;

internal static class DiscordExport
{
    internal static string DisplayName(string rawName, string job, bool isSelf, string localName, bool anonymize)
    {
        if (isSelf)
            return rawName == "YOU" && localName.Length > 0 ? localName : rawName;

        if (!anonymize) return rawName;
        if (rawName.Equals("Limit Break", StringComparison.OrdinalIgnoreCase)) return rawName;
        return string.IsNullOrEmpty(job) ? "Player" : job.ToUpperInvariant();
    }

    internal static string FormatMeter(Snapshot snap, Metric metric, Configuration config, MeterSettings settings, string localName)
    {
        var sb = new StringBuilder();
        var title = string.IsNullOrEmpty(snap.Title) ? "Encounter" : snap.Title;
        var metricLabel = metric switch
        {
            Metric.Rdps => snap.RdpsReady ? "rDPS" : "DPS",
            Metric.Healing => "Healing",
            Metric.Overhealing => "Overhealing",
            Metric.DamageTaken => "Damage Taken",
            Metric.HealingTaken => "Healing Taken",
            _ => "DPS",
        };

        var resultTag = snap.Killed ? " [Kill]"
                      : snap.BossHpPct >= 0f ? $" [{snap.BossHpPct:0.0}%]"
                      : string.Empty;

        sb.AppendLine("```");
        sb.Append($"{title}{resultTag} ({snap.Duration}) - {metricLabel}");
        if (!string.IsNullOrEmpty(snap.Zone)) sb.Append($" | {snap.Zone}");
        sb.AppendLine();

        var source = metric == Metric.Rdps && snap.RdpsReady && snap.RdpsRows is { } stamped
            ? stamped
            : snap.Rows;

        var rows = source
            .Where(r => !IinactLink.IsNpc(r))
            .Where(r => settings.ShowLimitBreak || !r.Name.Equals("Limit Break", StringComparison.OrdinalIgnoreCase))
            .Select(r => (Row: r, Val: MetricValue(r, metric), Rate: MetricRate(r, metric, snap.DurationSeconds)))
            .OrderByDescending(x => x.Val)
            .Take(16)
            .ToList();

        var denom = rows.Sum(x => x.Val);
        if (snap.DurationSeconds > 0 && denom > 0)
            sb.AppendLine($"Total: {Format.Short(denom)} ({Format.Short(denom / snap.DurationSeconds)}/s)");
        sb.AppendLine(new string('-', 56));

        var jobCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows.Count; i++)
        {
            var (r, val, rate) = rows[i];
            var name = DisplayName(r.Name, r.Job, r.IsSelf, localName, config.AnonymizeNames);
            if (config.AnonymizeNames && !r.IsSelf && !r.Name.Equals("Limit Break", StringComparison.OrdinalIgnoreCase))
            {
                jobCounts[name] = jobCounts.GetValueOrDefault(name) + 1;
                if (jobCounts[name] > 1) name = $"{name} #{jobCounts[name]}";
            }

            if (name.Length > 20) name = name[..19] + ".";
            var jobTag = string.IsNullOrEmpty(r.Job) ? "   " : r.Job.PadRight(3)[..3];
            var pct = denom > 0 ? val * 100.0 / denom : 0;
            var deaths = r.Deaths > 0 ? $"  D:{r.Deaths}" : string.Empty;
            var rateStr = rate > 0 ? $"{Format.Short(rate)}/s" : Format.Short(val);

            sb.AppendLine($"{i + 1,2}. [{jobTag}] {name,-20} {rateStr,9}  {pct,5:0.0}%{deaths}");
        }

        sb.Append("```");
        return sb.ToString();
    }

    internal static string FormatPvp(PvpScoreboard board, Configuration config, string localName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("```");
        sb.Append($"{board.Mode} ({board.Duration})");
        if (!string.IsNullOrEmpty(board.Zone)) sb.Append($" | {board.Zone}");
        sb.AppendLine();
        if (!string.IsNullOrEmpty(board.Banner)) sb.AppendLine(board.Banner);
        sb.AppendLine(new string('-', 62));
        sb.AppendLine($"{"#",2} {"Job",-3} {"Player",-18} {"Gr",2} {"K/D/A",-9} {"Damage",8} {"Heal",8}");

        var top = board.Rows.OrderByDescending(r => r.DamageDealt).Take(12).ToList();
        var selfRow = board.Rows.Find(r => r.IsSelf);
        if (selfRow is not null && !top.Contains(selfRow)) top.Add(selfRow);

        for (var i = 0; i < top.Count; i++)
        {
            var r = top[i];
            var rank = board.Rows.IndexOf(r) + 1;
            var grade = PvpGrades.Evaluate(r, board.TeamMode, board.DurationSeconds);
            var name = DisplayName(r.Name, r.Job, r.IsSelf, localName, config.AnonymizeNames);
            if (name.Length > 18) name = name[..17] + ".";
            var kda = $"{r.Kills}/{r.Deaths}/{r.Assists}";
            var mark = r.IsSelf ? "*" : " ";
            sb.AppendLine($"{rank,2}{mark}{r.Job,-3} {name,-18} {grade.Letter,2} {kda,-9} {Format.Short(r.DamageDealt),8} {Format.Short(r.HpRestored),8}");
        }

        sb.Append("```");
        return sb.ToString();
    }

    private static double MetricValue(MeterRow r, Metric metric) => metric switch
    {
        Metric.Rdps => r.RdpsDamage > 0 ? r.RdpsDamage : r.Damage,
        Metric.Healing => r.Healed,
        Metric.Overhealing => r.Healed * (r.OverHealPct / 100.0),
        Metric.DamageTaken => r.DamageTaken,
        Metric.HealingTaken => r.HealsTaken,
        _ => r.Damage,
    };

    private static double MetricRate(MeterRow r, Metric metric, int seconds)
    {
        var secs = Math.Max(1, seconds);
        return metric switch
        {
            Metric.Rdps => r.Rdps > 0 ? r.Rdps : r.Dps,
            Metric.Healing => r.Hps,
            Metric.Overhealing => (r.Healed * (r.OverHealPct / 100.0)) / secs,
            Metric.Damage => r.Dps,
            _ => 0,
        };
    }
}
