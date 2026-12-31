using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace DesMeter;

internal sealed class PveBest
{
    public string Boss = string.Empty;
    public string Zone = string.Empty;
    public string Job = string.Empty;
    public double BestDps;
    public double BestRdps;
    public double BestDamage;
    public int BestDurationSec;
    public int Kills;
    public DateTime AchievedAt;
}

internal sealed class PvpBest
{
    public string Mode = string.Empty;
    public string Zone = string.Empty;
    public string Job = string.Empty;
    public double BestGradeScore;
    public string BestGradeLetter = string.Empty;
    public long BestDamage;
    public int BestKills;
    public long BestHealing;
    public int BestAssists;
    public int Matches;
    public DateTime AchievedAt;
}

internal sealed class PersonalBestStore
{
    public Dictionary<string, PveBest> Pve = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PvpBest> Pvp = new(StringComparer.OrdinalIgnoreCase);
}

internal static class PersonalBests
{
    private static readonly object Gate = new();
    private static PersonalBestStore? store;
    private static string? path;

    private static PersonalBestStore Store
    {
        get
        {
            if (store is not null) return store;
            path = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "personal-bests.json");
            try
            {
                if (File.Exists(path))
                    store = JsonConvert.DeserializeObject<PersonalBestStore>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not load personal-bests.json: {ex.Message}");
            }
            store ??= new PersonalBestStore();
            return store;
        }
    }

    private static string PveKey(string zone, string boss, string job)
        => $"{zone.Trim()}|{boss.Trim()}|{job.Trim().ToUpperInvariant()}";

    private static string PvpKey(string mode, string zone, string job)
        => $"{mode.Trim()}|{zone.Trim()}|{job.Trim().ToUpperInvariant()}";

    internal static PveBest? GetPve(string zone, string boss, string job)
    {
        if (string.IsNullOrWhiteSpace(boss) || string.IsNullOrWhiteSpace(job)) return null;
        lock (Gate)
            return Store.Pve.TryGetValue(PveKey(zone, boss, job), out var b) ? b : null;
    }

    internal static PvpBest? GetPvp(string mode, string zone, string job)
    {
        if (string.IsNullOrWhiteSpace(mode) || string.IsNullOrWhiteSpace(job)) return null;
        lock (Gate)
            return Store.Pvp.TryGetValue(PvpKey(mode, zone, job), out var b) ? b : null;
    }

    internal static bool RecordPve(Snapshot snap)
    {
        if (snap.Pvp || !snap.Killed || snap.DurationSeconds < 30) return false;
        if (string.IsNullOrWhiteSpace(snap.Title)) return false;

        var self = snap.Rows.Find(r => r.IsSelf);
        if (self is null || string.IsNullOrWhiteSpace(self.Job) || self.Dps <= 0) return false;

        var key = PveKey(snap.Zone, snap.Title, self.Job);
        var isNew = false;

        lock (Gate)
        {
            var s = Store;
            if (!s.Pve.TryGetValue(key, out var rec))
            {
                s.Pve[key] = rec = new PveBest
                {
                    Boss = snap.Title,
                    Zone = snap.Zone,
                    Job = self.Job,
                    BestDps = self.Dps,
                    BestRdps = self.Rdps > 0 ? self.Rdps : self.Dps,
                    BestDamage = self.Damage,
                    BestDurationSec = snap.DurationSeconds,
                    Kills = 1,
                    AchievedAt = snap.CapturedAt,
                };
                isNew = true;
            }
            else
            {
                rec.Kills++;
                if (self.Dps > rec.BestDps)
                {
                    rec.BestDps = self.Dps;
                    rec.BestDamage = Math.Max(rec.BestDamage, self.Damage);
                    rec.BestDurationSec = snap.DurationSeconds;
                    rec.AchievedAt = snap.CapturedAt;
                    isNew = true;
                }
                var rdps = self.Rdps > 0 ? self.Rdps : self.Dps;
                if (rdps > rec.BestRdps)
                {
                    rec.BestRdps = rdps;
                    isNew = true;
                }
            }
            SaveLocked();
        }

        return isNew;
    }

    internal static bool RecordPvp(PvpScoreboard board)
    {
        var self = board.Rows.Find(r => r.IsSelf);
        if (self is null || string.IsNullOrWhiteSpace(self.Job)) return false;

        var grade = PvpGrades.Evaluate(self, board.TeamMode, board.DurationSeconds);
        var key = PvpKey(board.Mode, board.Zone, self.Job);
        var isNew = false;

        lock (Gate)
        {
            var s = Store;
            if (!s.Pvp.TryGetValue(key, out var rec))
            {
                s.Pvp[key] = new PvpBest
                {
                    Mode = board.Mode,
                    Zone = board.Zone,
                    Job = self.Job,
                    BestGradeScore = grade.Score,
                    BestGradeLetter = grade.Letter,
                    BestDamage = self.DamageDealt,
                    BestKills = self.Kills,
                    BestHealing = self.HpRestored,
                    BestAssists = self.Assists,
                    Matches = 1,
                    AchievedAt = board.CapturedAt,
                };
                isNew = true;
            }
            else
            {
                rec.Matches++;
                if (grade.Score > rec.BestGradeScore)
                {
                    rec.BestGradeScore = grade.Score;
                    rec.BestGradeLetter = grade.Letter;
                    rec.AchievedAt = board.CapturedAt;
                    isNew = true;
                }
                if (self.DamageDealt > rec.BestDamage) { rec.BestDamage = self.DamageDealt; isNew = true; }
                if (self.Kills > rec.BestKills) { rec.BestKills = self.Kills; isNew = true; }
                if (self.HpRestored > rec.BestHealing) { rec.BestHealing = self.HpRestored; isNew = true; }
                if (self.Assists > rec.BestAssists) rec.BestAssists = self.Assists;
            }
            SaveLocked();
        }

        return isNew;
    }

    private static void SaveLocked()
    {
        if (string.IsNullOrEmpty(path) || store is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonConvert.SerializeObject(store, Formatting.Indented));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not save personal-bests.json: {ex.Message}");
        }
    }
}
