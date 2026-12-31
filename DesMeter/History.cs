using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DesMeter;

internal sealed class History
{

    private const int Keep = 200;

    private readonly object gate = new();
    private readonly List<Snapshot> segments = new();

    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(60);

    private static readonly TimeSpan PulseEvery = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan Backstop = TimeSpan.FromMinutes(-5);

    private int overallFrom;

    private Snapshot? live;
    private float liveBossHpPct = -1f;
    private bool liveBossKilled;

    internal void NoteBossHp(float hpPct, bool dead)
    {
        lock (this.gate)
        {
            if (dead)
            {
                this.liveBossKilled = true;
                this.liveBossHpPct = 0f;
                return;
            }
            if (hpPct >= 0f && (this.liveBossHpPct < 0f || hpPct < this.liveBossHpPct))
                this.liveBossHpPct = hpPct;
        }
    }

    private Snapshot? overallCache;
    private Snapshot? overallFrom_;
    private int overallCount;
    private int overallCachedFrom = -1;

    private string? file;
    private string? beatFile;
    private DateTime nextBeat = DateTime.MinValue;

    internal void Open()
    {
        try
        {
            var dir = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "history");
            Directory.CreateDirectory(dir);
            this.file = Path.Combine(dir, "session.jsonl");
            this.beatFile = Path.Combine(dir, "heartbeat");

            var resuming = this.LastSeen() is { } gap && gap <= Grace && gap > Backstop;
            this.Beat();

            if (!resuming)
            {
                File.WriteAllText(this.file, string.Empty);

                Plugin.Log.Information("New session, history cleared.");
                return;
            }

            if (!File.Exists(this.file)) return;

            foreach (var line in File.ReadAllLines(this.file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                try
                {
                    if (JsonConvert.DeserializeObject<Snapshot>(line) is { } segment)
                        this.segments.Add(segment);
                }
                catch (JsonException)
                {
                }
            }

            Plugin.Log.Information($"Resumed session: {this.segments.Count} encounters.");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"History unavailable: {ex.Message}");
        }
    }

    private TimeSpan? LastSeen()
    {
        if (this.beatFile is null || !File.Exists(this.beatFile)) return null;

        var text = File.ReadAllText(this.beatFile).Trim();

        return DateTime.TryParse(text, CultureInfo.InvariantCulture,
                                 DateTimeStyles.RoundtripKind, out var last)
            ? DateTime.UtcNow - last
            : null;
    }

    private void Beat()
    {
        if (this.beatFile is null) return;

        try
        {
            File.WriteAllText(this.beatFile, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Heartbeat not written: {ex.Message}");
        }
    }

    internal void Pulse()
    {
        if (DateTime.UtcNow < this.nextBeat) return;

        this.nextBeat = DateTime.UtcNow.Add(PulseEvery);
        this.Beat();
    }

    internal Snapshot Observe(Snapshot next)
    {
        lock (this.gate)
        {
            if (this.Pvp)
            {
                this.ObservePvp(next);

                this.lastRaw = null;
                this.seen.Clear();
                return next;
            }

            if (this.lastRaw is { } previous && Ended(previous, next))
            {
                if (this.live is { } done) this.Archive(done);
                this.seen.Clear();
            }

            this.lastRaw = next;
            this.live = this.Gathered(next);
            return this.live;
        }
    }

    internal Snapshot? StalePvpSkirmish(Snapshot next)
    {
        lock (this.gate)
        {
            if (this.Pvp || this.segments.Count == 0) return null;
            var last = this.segments[^1];
            if (!last.Pvp || string.IsNullOrEmpty(last.Zone)) return null;
            return string.Equals(last.Zone, next.Zone, StringComparison.Ordinal) ? last : null;
        }
    }

    internal Snapshot? Continued(Snapshot next)
    {
        lock (this.gate)
        {
            if (this.Pvp || this.segments.Count == 0) return null;

            var filed = this.segments[^1];

            var gained = next.DurationSeconds - filed.DurationSeconds;
            if (gained < 0 || gained > (next.CapturedAt - filed.CapturedAt).TotalSeconds + 5) return null;

            var shared = 0;

            foreach (var row in next.Rows)
            {
                var was = filed.Rows.Find(r => r.Name == row.Name);
                if (was is null) continue;
                if (row.Damage + 0.5 < was.Damage) return null;
                shared++;
            }

            if (shared == 0 || shared * 2 < next.Rows.Count) return null;

            foreach (var row in filed.Rows) this.seen[row.Name] = row;
            return filed;
        }
    }

    private Snapshot? lastRaw;

    private readonly Dictionary<string, MeterRow> seen = new(StringComparer.Ordinal);

    private Snapshot Gathered(Snapshot next)
    {
        var active = 0;

        foreach (var row in next.Rows)
        {
            if (row.Damage <= 0 && row.Healed <= 0 && row.DamageTaken <= 0) continue;

            this.seen[row.Name] = row;
            active++;
        }

        if (this.seen.Count <= active) return next;

        var seconds = Math.Max(1, next.DurationSeconds);
        var shown = next.Rows.Where(r => !this.seen.ContainsKey(r.Name)).Concat(this.seen.Values).ToList();
        var damage = shown.Sum(r => r.Damage);
        var healed = shown.Sum(r => r.Healed);

        var rows = shown.Select(r => r with
        {
            Dps = r.Damage / seconds,
            Hps = r.Healed / seconds,
            DamagePct = damage > 0 ? r.Damage / damage * 100 : 0,
            HealedPct = healed > 0 ? r.Healed / healed * 100 : 0,
        }).ToList();

        return new Snapshot
        {
            Title = next.Title,
            Zone = next.Zone,
            TeamMode = next.TeamMode,
            Pvp = next.Pvp,
            Duration = next.Duration,
            DurationSeconds = next.DurationSeconds,
            CapturedAt = next.CapturedAt,
            StartedAt = next.StartedAt,
            LogFile = next.LogFile,
            LogOffset = next.LogOffset,
            RecordingFile = next.RecordingFile,
            TotalDamage = damage,
            RaidDps = damage / seconds,
            RaidHps = healed / seconds,
            MaxDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0,
            MaxHealed = rows.Count > 0 ? rows.Max(r => r.Healed) : 0,
            Rows = rows,
        };
    }

    internal Func<Snapshot, string, string?>? Record;

    internal Snapshot? Match => this.Pvp ? this.live : null;

    internal volatile bool Pvp;

    internal volatile string PvpTitle = "PvP";

    private void ObservePvp(Snapshot next)
    {

        if (this.pvpFinalScoreboard is not null)
        {
            this.live = this.pvpFinalScoreboard;
            return;
        }

        if (next.DurationSeconds < this.pvpLastSeconds / 2)
            foreach (var t in this.pvpTally.Values) t.Reset();

        this.pvpLastSeconds = next.DurationSeconds;

        var baseline = !this.pvpPrimed;
        this.pvpPrimed = true;

        var gained = false;

        foreach (var row in next.Rows)
        {
            if (!this.pvpTally.TryGetValue(row.Name, out var tally))
                this.pvpTally[row.Name] = tally = new Tally();

            if (baseline) tally.Baseline(row);
            else gained |= tally.Take(row);
        }

        if (gained && this.pvpStarted is null)
        {
            this.pvpStarted = next.CapturedAt.AddSeconds(-Math.Max(0, next.DurationSeconds));

            this.pvpLogFile = next.LogFile;
            this.pvpLogOffset = next.LogOffset;
        }

        this.live = this.pvpStarted is null ? null : this.StickySnapshot(next);
    }

    private readonly Dictionary<string, Tally> pvpTally = new(StringComparer.Ordinal);
    private int pvpLastSeconds;
    private DateTime? pvpStarted;
    private string pvpLogFile = string.Empty;
    private long pvpLogOffset;
    private Snapshot? pvpFinalScoreboard;

    internal Snapshot ApplyPvpScoreboard(PvpScoreboard board)
    {
        lock (this.gate)
        {
            var seconds = Math.Max(1, board.DurationSeconds);
            var totalDmg = board.Rows.Sum(r => (double)r.DamageDealt);
            var totalHeal = board.Rows.Sum(r => (double)r.HpRestored);

            var rows = board.Rows.Select(r => new MeterRow(
                r.Name,
                r.Job,
                r.DamageDealt / (double)seconds,
                r.DamageDealt,
                totalDmg > 0 ? r.DamageDealt / totalDmg * 100d : 0d,
                r.HpRestored / (double)seconds,
                r.HpRestored,
                totalHeal > 0 ? r.HpRestored / totalHeal * 100d : 0d,
                r.Deaths,
                r.IsSelf)
            {
                DamageTaken = r.DamageTaken,
                Team = r.Team,
            }).ToList();

            var zone = !string.IsNullOrEmpty(this.live?.Zone) ? this.live.Zone : board.Zone;
            var started = this.pvpStarted ?? board.CapturedAt.AddSeconds(-seconds);

            var built = new Snapshot
            {
                Title = board.Mode,
                Pvp = true,
                TeamMode = board.TeamMode,
                Zone = zone,
                Duration = board.Duration,
                DurationSeconds = seconds,
                CapturedAt = board.CapturedAt,
                StartedAt = started,
                LogFile = this.pvpLogFile,
                LogOffset = this.pvpLogOffset,
                TotalDamage = totalDmg,
                RaidDps = totalDmg / seconds,
                RaidHps = totalHeal / seconds,
                MaxDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0,
                MaxHealed = rows.Count > 0 ? rows.Max(r => r.Healed) : 0,
                Rows = rows,
                Scoreboard = board,
            };

            this.pvpFinalScoreboard = built;
            this.live = built;
            this.overallCache = null;
            PersonalBests.RecordPvp(board);
            return built;
        }
    }

    private bool pvpPrimed = true;

    private sealed class Tally
    {
        internal MeterRow Latest = null!;
        internal double Damage, Healed, Taken, HealsTaken;
        internal int Deaths;

        internal bool Counted;

        private double lastDamage, lastHealed, lastTaken, lastHealsTaken;
        private int lastDeaths;

        internal void Baseline(MeterRow row)
        {
            this.Latest = row;
            this.lastDamage = row.Damage;
            this.lastHealed = row.Healed;
            this.lastTaken = row.DamageTaken;
            this.lastHealsTaken = row.HealsTaken;
            this.lastDeaths = row.Deaths;
        }

        internal bool Take(MeterRow row)
        {
            this.Latest = row;

            var before = this.Damage + this.Healed + this.Taken + this.HealsTaken + this.Deaths;

            this.Damage += Gain(ref this.lastDamage, row.Damage);
            this.Healed += Gain(ref this.lastHealed, row.Healed);
            this.Taken += Gain(ref this.lastTaken, row.DamageTaken);
            this.HealsTaken += Gain(ref this.lastHealsTaken, row.HealsTaken);

            var d = (double)this.lastDeaths;
            this.Deaths += (int)Gain(ref d, row.Deaths);
            this.lastDeaths = (int)d;

            var gained = this.Damage + this.Healed + this.Taken + this.HealsTaken + this.Deaths > before;
            this.Counted |= gained;
            return gained;
        }

        private static double Gain(ref double last, double now)
        {
            var gain = now > last ? now - last : 0;
            last = now;
            return gain;
        }

        internal void Reset()
        {
            this.lastDamage = this.lastHealed = this.lastTaken = this.lastHealsTaken = 0;
            this.lastDeaths = 0;
        }
    }

    private Snapshot StickySnapshot(Snapshot next)
    {
        var seconds = Math.Max(1, (int)(next.CapturedAt - (this.pvpStarted ?? next.StartedAt)).TotalSeconds);
        var tallies = this.pvpTally.Values.Where(t => t.Counted).ToList();

        var damage = tallies.Sum(t => t.Damage);
        var healed = tallies.Sum(t => t.Healed);

        var mode = Teams.Mode;

        var rows = tallies.Select(t => t.Latest with
        {
            Team = mode == 0 ? -1 : Teams.Of(t.Latest.Name),
            Damage = t.Damage,
            Healed = t.Healed,
            Deaths = t.Deaths,
            DamageTaken = t.Taken,
            HealsTaken = t.HealsTaken,
            Dps = t.Damage / seconds,
            Hps = t.Healed / seconds,
            DamagePct = damage > 0 ? t.Damage / damage * 100 : 0,
            HealedPct = healed > 0 ? t.Healed / healed * 100 : 0,
        }).ToList();

        var span = TimeSpan.FromSeconds(seconds);

        return new Snapshot
        {
            Title = this.PvpTitle,
            Pvp = true,
            TeamMode = mode,
            Zone = next.Zone,
            Duration = $"{(int)span.TotalMinutes:00}:{span.Seconds:00}",
            DurationSeconds = seconds,
            CapturedAt = next.CapturedAt,
            StartedAt = this.pvpStarted ?? next.StartedAt,
            LogFile = this.pvpLogFile,
            LogOffset = this.pvpLogOffset,
            TotalDamage = damage,
            RaidDps = damage / seconds,
            RaidHps = healed / seconds,
            MaxDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0,
            MaxHealed = rows.Count > 0 ? rows.Max(r => r.Healed) : 0,
            Rows = rows,
        };
    }

    internal static bool Ended(Snapshot previous, Snapshot next)
    {
        if (next.TotalDamage >= previous.TotalDamage) return false;

        var shared = 0;
        var fell = 0;

        foreach (var row in next.Rows)
        {
            var was = previous.Rows.Find(r => r.Name == row.Name);
            if (was is not { Damage: > 0 }) continue;

            shared++;
            if (row.Damage < was.Damage) fell++;
        }

        return shared == 0 || fell * 2 > shared;
    }

    private void Archive(Snapshot done)
    {

        if (done.DurationSeconds <= 0 || done.Rows.Count == 0) return;

        if (this.AlreadyFiled(done)) return;

        if (!done.Pvp && !done.Imported && done.BossHpPct < 0f && this.liveBossHpPct >= 0f)
        {
            done.Killed = this.liveBossKilled || this.liveBossHpPct <= 0f;
            done.BossHpPct = done.Killed ? 0f : this.liveBossHpPct;
        }
        this.liveBossHpPct = -1f;
        this.liveBossKilled = false;

        if (!done.Pvp && done.Killed)
            PersonalBests.RecordPve(done);

        this.segments.Add(done);
        if (this.segments.Count > Keep) this.segments.RemoveAt(0);

        if (this.Record is { } record && this.file is not null)
            done.RecordingFile = record(done, Path.Combine(Path.GetDirectoryName(this.file)!, "recordings")) ?? done.RecordingFile;

        Probe.Line($"archived \"{done.Title}\" {done.Duration} ({done.DurationSeconds}s) "
                 + $"damage={done.TotalDamage:N0} rows={done.Rows.Count} zone={done.Zone}");

        if (this.file is null) return;

        try
        {
            File.AppendAllText(this.file, JsonConvert.SerializeObject(done) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not write encounter to history: {ex.Message}");
        }
    }

    private bool AlreadyFiled(Snapshot candidate)
    {
        for (var i = this.segments.Count - 1; i >= 0 && i >= this.segments.Count - 5; i--)
        {
            var seen = this.segments[i];

            if (seen.DurationSeconds == candidate.DurationSeconds
             && string.Equals(seen.Title, candidate.Title, StringComparison.Ordinal)
             && Math.Abs(seen.TotalDamage - candidate.TotalDamage) < 0.5)
                return true;
        }

        return false;
    }

    internal void TerritoryChanged()
    {
        lock (this.gate)
        {
            if (this.live is { } last) this.Archive(last);
            this.live = null;
            this.liveBossHpPct = -1f;
            this.liveBossKilled = false;
            this.overallFrom = this.segments.Count;
            this.overallCache = null;

            this.pvpTally.Clear();
            this.pvpLastSeconds = 0;
            this.pvpStarted = null;
            this.pvpLogFile = string.Empty;
            this.pvpLogOffset = 0;
            this.pvpFinalScoreboard = null;
            this.pvpPrimed = false;
        }
    }

    internal Snapshot? Overall()
    {
        lock (this.gate)
        {

            if (this.overallCache is not null
                && ReferenceEquals(this.overallFrom_, this.live)
                && this.overallCount == this.segments.Count
                && this.overallCachedFrom == this.overallFrom)
                return this.overallCache;

            var scope = new List<Snapshot>();

            for (var i = this.overallFrom; i < this.segments.Count; i++) scope.Add(this.segments[i]);

            if (this.live is { DurationSeconds: > 0 } current && current.Rows.Count > 0)
                scope.Add(current);

            if (scope.Count == 0) return null;

            var seconds = scope.Sum(x => x.DurationSeconds);
            if (seconds <= 0) return null;

            var totals = new Dictionary<string, MeterRow>(StringComparer.Ordinal);

            foreach (var row in scope.SelectMany(x => x.Rows))
            {
                if (totals.TryGetValue(row.Name, out var running))
                {
                    totals[row.Name] = running with
                    {
                        Damage = running.Damage + row.Damage,
                        Healed = running.Healed + row.Healed,
                        DamageTaken = running.DamageTaken + row.DamageTaken,
                        HealsTaken = running.HealsTaken + row.HealsTaken,
                        Deaths = running.Deaths + row.Deaths,

                        Job = string.IsNullOrEmpty(row.Job) ? running.Job : row.Job,
                    };
                }
                else
                {
                    totals[row.Name] = row;
                }
            }

            var damage = totals.Values.Sum(r => r.Damage);
            var healed = totals.Values.Sum(r => r.Healed);

            var rows = totals.Values.Select(r => r with
            {
                Dps = r.Damage / seconds,
                Hps = r.Healed / seconds,
                DamagePct = damage > 0 ? r.Damage / damage * 100 : 0,
                HealedPct = healed > 0 ? r.Healed / healed * 100 : 0,
            }).ToList();

            var built = new Snapshot
            {
                Title = "Overall",

                TeamMode = scope[^1].TeamMode,
                Zone = scope[^1].Zone,
                Duration = $"{seconds / 60:00}:{seconds % 60:00}",
                DurationSeconds = seconds,
                CapturedAt = scope[^1].CapturedAt,
                RaidDps = damage / seconds,
                RaidHps = healed / seconds,
                TotalDamage = damage,
                MaxDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0,
                MaxHealed = rows.Count > 0 ? rows.Max(r => r.Healed) : 0,
                Rows = rows,
            };

            this.overallCache = built;
            this.overallFrom_ = this.live;
            this.overallCount = this.segments.Count;
            this.overallCachedFrom = this.overallFrom;

            return built;
        }
    }

    internal void Clear()
    {
        lock (this.gate)
        {
            this.segments.Clear();
            this.live = null;
            this.liveBossHpPct = -1f;
            this.liveBossKilled = false;
            this.lastRaw = null;
            this.seen.Clear();
            this.overallFrom = 0;
            this.overallCache = null;
            this.overallFrom_ = null;
            this.overallCachedFrom = -1;
            this.pvpTally.Clear();
            this.pvpLastSeconds = 0;
            this.pvpStarted = null;
            this.pvpLogFile = string.Empty;
            this.pvpLogOffset = 0;
            this.pvpFinalScoreboard = null;

            if (this.file is null) return;

            try
            {
                File.WriteAllText(this.file, string.Empty);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"Could not empty the session file: {ex.Message}");
            }
        }

        Probe.Line("history cleared by hand");
    }

    internal int OverallCount
    {
        get { lock (this.gate) return this.segments.Count - this.overallFrom + (this.live is null ? 0 : 1); }
    }

    internal List<Snapshot> Recent()
    {
        lock (this.gate) return Enumerable.Reverse(this.segments).ToList();
    }

    internal int Import(IEnumerable<Snapshot> imported)
    {
        var added = 0;
        lock (this.gate)
        {
            foreach (var s in imported)
            {
                var dup = this.segments.Exists(existing =>
                    Math.Abs((existing.StartedAt - s.StartedAt).TotalSeconds) < 10
                    && Math.Abs(existing.DurationSeconds - s.DurationSeconds) <= 5
                    && string.Equals(existing.Title, s.Title, StringComparison.OrdinalIgnoreCase));
                if (dup) continue;

                this.segments.Add(s);
                added++;
            }

            if (added > 0)
            {
                this.segments.Sort((a, b) => a.StartedAt.CompareTo(b.StartedAt));
                while (this.segments.Count > Keep) this.segments.RemoveAt(0);
            }
        }
        return added;
    }

    internal void Flush()
    {
        lock (this.gate)
        {
            if (this.live is { } last) this.Archive(last);
            this.live = null;
        }
    }
}
