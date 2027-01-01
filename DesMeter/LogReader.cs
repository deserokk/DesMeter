using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesMeter;

internal sealed class AbilityLine
{
    public string Name = string.Empty;
    public int Casts;
    public int Hits;

    public long Direct;

    public long Raw;

    public int Crits;
    public int DirectHits;
    public long MaxHit;

    public double TickAmount;

    public double TickRaw;
    public int Ticks;

    public double Uptime;

    public double Absorbed;

    public double Amount => this.Direct + this.TickAmount + this.Absorbed;

    public double Overheal => this.Raw + this.TickRaw > 0 ? 1 - ((this.Direct + this.TickAmount) / (this.Raw + this.TickRaw)) : 0;
}

internal readonly record struct RecapEvent(
    DateTime At,
    bool IsHeal,
    string Ability,
    string Source,
    long Amount,
    long HpAfter,
    long MaxHp,
    string Mits);

internal sealed record DeathRecap(
    TimeSpan FightOffset,
    string KillingBlow,
    string Killer,
    List<RecapEvent> Events);

internal sealed record TargetSplit(string Target, double Damage, int Hits);

internal readonly record struct MistakeEvent(TimeSpan FightOffset, string Kind, string Ability, string Source, int Stacks);

internal sealed class FightAbilities
{
    public readonly Dictionary<string, List<AbilityLine>> Damage = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<AbilityLine>> Healing = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<AbilityLine>> Taken = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<AbilityLine>> Mitigation = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<TargetSplit>> TargetSplits = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<DeathRecap>> DeathRecaps = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<MistakeEvent>> Mistakes = new(StringComparer.Ordinal);
    public Dictionary<string, RdpsSummary> Rdps = new(StringComparer.Ordinal);

    public const int TimelineBinSeconds = 5;
    public double[] RaidTimeline = Array.Empty<double>();
    public readonly Dictionary<string, double[]> PlayerTimelines = new(StringComparer.Ordinal);

    public Dictionary<string, double> GcdUptime = new(StringComparer.Ordinal);

    public bool IsWipe;

    public readonly Dictionary<string, (int Effective, int Wipe)> Deaths = new(StringComparer.Ordinal);

    public readonly List<(TimeSpan Offset, string Player, bool IsWipe)> DeathOrder = new();

    public double Seconds;

    public string? Problem;

    public string Recording = string.Empty;
}

internal static class LogReader
{

    private static readonly TimeSpan LeadIn = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan Tail = TimeSpan.FromSeconds(3);

    internal static Func<HashSet<uint>>? LimitBreaks;

    private static HashSet<uint>? limitBreaks;

    internal static Func<Dictionary<uint, (float CastSec, float RecastSec)>>? GcdActions;

    private static Dictionary<uint, (float CastSec, float RecastSec)>? gcdActions;

    internal static Func<Dictionary<uint, DamageKind>>? ActionDamageKinds;

    private static Dictionary<uint, DamageKind>? actionDamageKinds;

    private static DamageKind GetDamageKind(string idHex)
    {
        actionDamageKinds ??= ActionDamageKinds?.Invoke() ?? new Dictionary<uint, DamageKind>();
        return uint.TryParse(idHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            && actionDamageKinds.TryGetValue(id, out var kind)
            ? kind
            : DamageKind.Unknown;
    }

    private static bool TryGetGcd(string idHex, out (float CastSec, float RecastSec) info)
    {
        gcdActions ??= GcdActions?.Invoke() ?? new Dictionary<uint, (float, float)>();
        if (uint.TryParse(idHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            && gcdActions.TryGetValue(id, out info))
            return true;

        info = default;
        return false;
    }

    private static bool IsLimitBreak(string idHex)
    {
        limitBreaks ??= LimitBreaks?.Invoke() ?? new HashSet<uint>();
        return uint.TryParse(idHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && limitBreaks.Contains(id);
    }

    internal static Task<FightAbilities> ReadAsync(Snapshot fight, string localName, CancellationToken cancel)
        => Task.Run(() => Read(fight, localName, cancel), cancel);

    internal static void StampRdpsAsync(Snapshot fight, string localName)
    {
        if (fight.RdpsReady || fight.RdpsQueued || fight.Pvp || fight.Title == "Overall"
            || string.IsNullOrEmpty(fight.LogFile) || fight.Rows.Count == 0)
            return;

        fight.RdpsQueued = true;

        Task.Run(() =>
        {
            try
            {
                var abilities = Read(fight, localName, CancellationToken.None);
                if (abilities.Problem is not null || abilities.Rdps.Count == 0) return;

                var seconds = Math.Max(1.0, abilities.Seconds > 0 ? abilities.Seconds : fight.DurationSeconds);
                var updated = new List<MeterRow>(fight.Rows.Count);

                foreach (var r in fight.Rows)
                {
                    var key = r.Name == "YOU" && localName.Length > 0 ? localName : r.Name;
                    var dds = 0;
                    var vulns = 0;
                    if (abilities.Mistakes.TryGetValue(key, out var mlist))
                    {
                        foreach (var m in mlist)
                        {
                            if (m.Kind == "Damage Down") dds++;
                            else vulns++;
                        }
                    }

                    if (abilities.Rdps.TryGetValue(key, out var summary))
                    {
                        var delta = summary.BuffsGiven - summary.BuffsReceived;
                        updated.Add(r with
                        {
                            RdpsDamage = Math.Max(0, r.Damage + delta),
                            Rdps = Math.Max(0, r.Dps + (delta / seconds)),
                            DamageDowns = dds,
                            Vulns = vulns,
                        });
                    }
                    else
                    {
                        updated.Add(r with
                        {
                            RdpsDamage = r.Damage,
                            Rdps = r.Dps,
                            DamageDowns = dds,
                            Vulns = vulns,
                        });
                    }
                }

                fight.RdpsRows = updated;
                fight.RdpsReady = true;
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Post-combat rDPS stamp failed: {ex.Message}");
            }
        });
    }

    private enum Kind { Damage, Heal, Taken, Mitigation }

    private sealed class Pending
    {
        public Kind Kind;
        public AbilityLine Line = null!;
        public string Attacker = string.Empty;
        public string SourceName = string.Empty;
        public string TargetName = string.Empty;
        public long Amount;
        public long HpBefore;
        public bool Crit;
        public bool DirectHit;
        public bool GuaranteedCrit;
        public bool GuaranteedDh;
        public List<ActiveBuff>? ExternalBuffs;
        public DamageKind DamageKind;
        public List<ActiveMit>? ActiveMits;
        public DateTime At;
    }

    private sealed class TimedMit
    {
        public string StatusHex = string.Empty;
        public string Source = string.Empty;
        public string Name = string.Empty;
        public double PhysPct;
        public double MagPct;
        public DateTime ExpiresAt;
    }

    private sealed class TimedBuff
    {
        public string StatusHex = string.Empty;
        public string Source = string.Empty;
        public string Name = string.Empty;
        public double FlatPct;
        public double CritPct;
        public double DirectHitPct;
        public DateTime ExpiresAt;
    }

    private sealed class TickRow
    {
        public List<(string Source, string Status, List<ActiveBuff>? Buffs)> Active = null!;
        public long Amount;
        public long Effective;
    }

    private sealed class ShieldApp
    {
        public string Source = string.Empty;
        public string Status = string.Empty;
        public double Left;
        public bool Up = true;
    }

    private sealed class GroundEntry
    {
        public string Source = string.Empty;
        public DateTime AppliedAt;
        public DateTime LastTickAt = DateTime.MinValue;
    }

    private sealed class KardiaCast
    {
        public string Source = string.Empty;
        public DateTime At;
        public bool Used;
    }

    private static readonly HashSet<string> KardiaTriggers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dosis", "Dosis II", "Dosis III",
        "Phlegma", "Phlegma II", "Phlegma III",
        "Eukrasian Dosis", "Eukrasian Dosis II", "Eukrasian Dosis III",
        "Dyskrasia", "Dyskrasia II",
        "Toxikon", "Toxikon II",
        "Pneuma",
    };

    private static bool IsEnemy(string id) => id.Length > 0 && id[0] == '4';

    private static FightAbilities Read(Snapshot fight, string localName, CancellationToken cancel)
    {
        var result = new FightAbilities();

        var logFile = fight.LogFile;
        if (!string.IsNullOrEmpty(logFile) && !File.Exists(logFile))
        {
            var archive = Path.Combine(Path.GetDirectoryName(logFile) ?? string.Empty, "fflogsarchive");
            if (Directory.Exists(archive))
            {
                foreach (var candidate in Directory.EnumerateFiles(archive, "*-" + Path.GetFileName(logFile)))
                {
                    logFile = candidate;
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile))
        {
            result.Problem = "The network log for this fight isn't there any more.";
            return result;
        }

        var players = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in fight.Rows) players.Add(row.Name == "YOU" && localName.Length > 0 ? localName : row.Name);

        var from = (fight.StartedAt - LeadIn).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var to = (fight.CapturedAt + Tail).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        var tables = new Dictionary<(Kind, string Player, string Ability), AbilityLine>();
        var pending = new Dictionary<(string Target, string Seq), List<Pending>>();
        var applied = new Dictionary<(string Target, string Status, string Source), DateTime>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var statusNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ownerOf = new Dictionary<string, string>(StringComparer.Ordinal);

        var zeroed = new HashSet<string>(StringComparer.Ordinal);

        var tickingAlone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var shieldPct = new Dictionary<string, (int Pct, long MaxHp)>(StringComparer.Ordinal);
        var shieldWaiting = new Dictionary<string, List<(string Source, string Status)>>(StringComparer.Ordinal);
        var shieldRise = new Dictionary<string, (DateTime At, double Amount)>(StringComparer.Ordinal);
        var shields = new Dictionary<string, List<ShieldApp>>(StringComparer.Ordinal);

        void PlaceShield(string target, string source, string status, double size)
        {
            if (!shields.TryGetValue(target, out var list)) shields[target] = list = new List<ShieldApp>();

            foreach (var app in list)
            {
                if (app.Status != status || app.Left <= 0) continue;
                size += app.Left;
                app.Left = 0;
                app.Up = false;
            }

            list.Add(new ShieldApp { Source = source, Status = status, Left = size });
        }

        double ShieldReading(string target, int pct, long maxHp, DateTime at, bool absorbedHit)
        {
            var had = shieldPct.TryGetValue(target, out var was);
            shieldPct[target] = (pct, maxHp);

            if (!had && !(shieldWaiting.TryGetValue(target, out var first) && first.Count > 0)) return 0;
            if (!had) was = (0, maxHp);

            var delta = pct - was.Pct;

            if (delta > 0)
            {
                var size = delta * maxHp / 100.0;

                if (shieldWaiting.TryGetValue(target, out var waiting) && waiting.Count > 0)
                {
                    foreach (var (source, status) in waiting) PlaceShield(target, source, status, size / waiting.Count);
                    waiting.Clear();
                }
                else
                {
                    shieldRise[target] = (at, size);
                }

                return 0;
            }

            if (delta >= 0 || !absorbedHit || !shields.TryGetValue(target, out var up)) return 0;

            var totalAbsorbed = -delta * maxHp / 100.0;
            var amount = totalAbsorbed;

            foreach (var app in up)
            {
                if (amount <= 0) break;
                if (app.Left <= 0) continue;

                var take = Math.Min(app.Left, amount);
                app.Left -= take;
                amount -= take;
                Credit(app, take);
            }

            if (amount > 0)
            {
                var standing = up.FindAll(a => a.Up);
                foreach (var app in standing) Credit(app, amount / standing.Count);
            }

            return totalAbsorbed;
        }

        void Credit(ShieldApp app, double amount)
        {
            if (players.Contains(app.Source)) LineFor(Kind.Heal, app.Source, Label(app.Source, app.Status)).Absorbed += amount;
        }

        var hpNow = new Dictionary<string, long>(StringComparer.Ordinal);
        var maxHpNow = new Dictionary<string, long>(StringComparer.Ordinal);

        var used = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var actionOf = new Dictionary<(string Source, string Status), string>();

        var spans = new Dictionary<(string Source, string Label, string Status), List<(DateTime Start, DateTime End)>>();
        var open = new Dictionary<(string Target, string Status, string Source), ((string, string, string) Slot, int Index)>();

        string Label(string source, string status) => actionOf.GetValueOrDefault((source, status), status);

        var dots = new List<TickRow>();
        var hots = new List<TickRow>();
        var activeDots = new Dictionary<string, List<(string Source, string Status)>>(StringComparer.Ordinal);

        var expires = new Dictionary<(string Target, string Source, string Status), DateTime>();
        var tickState = new Dictionary<(string Target, string Source, string Status), (DateTime LastTick, int Used)>();
        var dotBuffs = new Dictionary<(string Target, string Source, string Status), List<ActiveBuff>?>();

        var groundActive = new Dictionary<string, List<GroundEntry>>(StringComparer.OrdinalIgnoreCase);
        var kardionOn = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var kardiaCasts = new List<KardiaCast>();

        var rdps = new RdpsCalculator();
        var allyBuffs = new Dictionary<string, List<TimedBuff>>(StringComparer.Ordinal);
        var targetDebuffs = new Dictionary<string, List<TimedBuff>>(StringComparer.Ordinal);
        var selfGuarantee = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        var gcdCasts = new Dictionary<string, List<(DateTime Start, DateTime Resolve, float CastSec, float RecastSec)>>(StringComparer.Ordinal);
        var castStarts = new Dictionary<(string Player, string ActionId), (DateTime At, double CastSec)>();
        var partyEnemyHits = new List<DateTime>();

        var playerDeaths = new List<(DateTime At, string Player)>();
        var deadAtEnd = new HashSet<string>(StringComparer.Ordinal);
        DateTime? lastRez = null;
        var recentRecap = new Dictionary<string, List<RecapEvent>>(StringComparer.Ordinal);
        var rawRecaps = new Dictionary<string, List<(DateTime At, string Blow, string Killer, List<RecapEvent> Events)>>(StringComparer.Ordinal);
        var rawMistakes = new Dictionary<string, List<(DateTime At, string Kind, string Ability, string Source, int Stacks)>>(StringComparer.Ordinal);
        var activeMistakes = new Dictionary<(string Player, string Status), (DateTime LastAt, DateTime ExpiresAt, int Stacks)>();
        var lastEnemyAction = new Dictionary<(string Player, string SourceId), (DateTime At, string Ability)>();
        var lastEnemyActionByName = new Dictionary<(string Player, string Source), (DateTime At, string Ability)>();
        var lastEnemyActionAny = new Dictionary<string, (DateTime At, string Ability, string Source)>(StringComparer.Ordinal);
        var targetTotals = new Dictionary<(string Player, string Target), (double Damage, int Hits)>();
        var damageEvents = new List<(DateTime At, string Player, long Amount)>();

        var allyMits = new Dictionary<string, List<TimedMit>>(StringComparer.Ordinal);
        var enemyMits = new Dictionary<string, List<TimedMit>>(StringComparer.Ordinal);

        List<ActiveMit>? SnapshotMits(string playerId, string enemyId, DateTime at)
        {
            List<ActiveMit>? list = null;

            void Collect(Dictionary<string, List<TimedMit>> map, string entityId)
            {
                if (!map.TryGetValue(entityId, out var entries) || entries.Count == 0) return;
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    var m = entries[i];
                    if (m.ExpiresAt < at)
                    {
                        entries.RemoveAt(i);
                        continue;
                    }
                    list ??= new List<ActiveMit>(4);
                    list.Add(new ActiveMit(m.Source, m.Name, m.PhysPct, m.MagPct));
                }
            }

            Collect(allyMits, playerId);
            Collect(enemyMits, enemyId);
            return list;
        }

        List<ActiveBuff>? SnapshotExternalBuffs(string attackerId, string attackerName, string targetId, DateTime at)
        {
            List<ActiveBuff>? list = null;

            void Collect(Dictionary<string, List<TimedBuff>> map, string entityId)
            {
                if (!map.TryGetValue(entityId, out var entries) || entries.Count == 0) return;
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    var b = entries[i];
                    if (b.ExpiresAt < at)
                    {
                        entries.RemoveAt(i);
                        continue;
                    }
                    if (b.Source == attackerName) continue;
                    list ??= new List<ActiveBuff>(4);
                    list.Add(new ActiveBuff(b.Source, b.Name, b.FlatPct, b.CritPct, b.DirectHitPct));
                }
            }

            Collect(allyBuffs, attackerId);
            Collect(targetDebuffs, targetId);
            return list;
        }

        List<(string Source, string Status)> EligibleTicks(
            string target, List<(string Source, string Status)> on, string stamp, Dictionary<string, int> maxMap)
        {
            var now = ParseTime(stamp);
            on.RemoveAll(a => expires.TryGetValue((target, a.Source, a.Status), out var until) && until.AddSeconds(0.5) < now);

            var ready = new List<(string Source, string Status)>(on.Count);
            foreach (var a in on)
            {
                var st = tickState.GetValueOrDefault((target, a.Source, a.Status));
                if (st.LastTick != DateTime.MinValue && (now - st.LastTick).TotalMilliseconds <= 2700.0) continue;
                ready.Add(a);
            }

            if (ready.Count > 1)
            {
                var uncapped = ready.FindAll(a =>
                {
                    var max = maxMap.GetValueOrDefault(a.Status, 0);
                    if (max <= 0) return true;
                    return tickState.GetValueOrDefault((target, a.Source, a.Status)).Used < max;
                });
                if (uncapped.Count > 0) ready = uncapped;
            }

            foreach (var a in ready)
            {
                var st = tickState.GetValueOrDefault((target, a.Source, a.Status));
                tickState[(target, a.Source, a.Status)] = (now, st.Used + 1);
            }

            return ready;
        }
        var activeHots = new Dictionary<string, List<(string Source, string Status)>>(StringComparer.Ordinal);

        DateTime? first = null;
        DateTime last = default;

        AbilityLine LineFor(Kind kind, string player, string ability)
        {
            if (!tables.TryGetValue((kind, player, ability), out var line))
                tables[(kind, player, ability)] = line = new AbilityLine { Name = ability };
            return line;
        }

        AbilityLine TakenLine(string player, string id, string name)
        {
            var line = LineFor(Kind.Taken, player, "#" + id);
            if (line.Name.StartsWith('#')) line.Name = name.StartsWith("unknown_", StringComparison.Ordinal) || name.Length == 0 ? "Attack" : name;
            return line;
        }

        void Hold(string target, string seq, Pending p)
        {
            if (!pending.TryGetValue((target, seq), out var list)) pending[(target, seq)] = list = new List<Pending>(1);
            list.Add(p);
        }

        var recorded = new List<(string At, string Entity, int Shield, long MaxHp)>();
        var recordingRises = 0;

        if (fight.RecordingFile.Length > 0 && File.Exists(fight.RecordingFile))
        {
            foreach (var line in File.ReadLines(fight.RecordingFile))
            {
                var r = line.Split('|');
                if (r.Length >= 3 && r[0] == "o") ownerOf.TryAdd(r[1], r[2]);
                else if (r.Length >= 6 && r[0] == "s") recorded.Add((r[1], r[2], int.Parse(r[3], CultureInfo.InvariantCulture), ParseLong(r[5])));
            }
        }

        var nextRecorded = 0;

        using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        if (fight.LogOffset > 0 && fight.LogOffset < stream.Length) stream.Seek(Math.Max(0, fight.LogOffset - 65536), SeekOrigin.Begin);

        using var reader = new StreamReader(stream);
        if (stream.Position > 0) reader.ReadLine();

        string? raw;
        var count = 0;

        var isDummy = fight.Title.Contains("Striking Dummy", StringComparison.OrdinalIgnoreCase);

        while ((raw = reader.ReadLine()) != null)
        {
            if ((++count & 0x3FFF) == 0) cancel.ThrowIfCancellationRequested();

            var bar = raw.IndexOf('|');
            if (bar < 0 || raw.Length < bar + 20) continue;

            var stamp = raw.AsSpan(bar + 1, 19);

            if (raw.StartsWith("03|", StringComparison.Ordinal))
            {
                var c = raw.Split('|', 8);
                if (c.Length > 6)
                {
                    names[c[2]] = c[3];
                    if (c[6].Length > 0 && c[6].TrimStart('0').Length > 0) ownerOf[c[2]] = c[6];
                }
            }

            if (stamp.CompareTo(from, StringComparison.Ordinal) < 0) continue;
            if (stamp.CompareTo(to, StringComparison.Ordinal) > 0) break;

            if (nextRecorded < recorded.Count && raw.Length >= bar + 24)
            {
                var fine = raw.AsSpan(bar + 1, 23);

                while (nextRecorded < recorded.Count && fine.CompareTo(recorded[nextRecorded].At, StringComparison.Ordinal) >= 0)
                {
                    var (atText, entity, shield, maxHp) = recorded[nextRecorded++];

                    var known = shieldPct.TryGetValue(entity, out var was);
                    if (known && shield <= was.Pct) continue;
                    if (known) recordingRises++;

                    ShieldReading(entity, shield, maxHp, ParseTime(atText), absorbedHit: false);
                }
            }

            var type = raw.AsSpan(0, bar);

            if (type is "20")
            {

                var f = raw.Split('|', 10);
                if (f.Length >= 9 && players.Contains(f[3]))
                {
                    var ct = double.TryParse(f[8], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) ? secs : 0;
                    castStarts[(f[3], f[4])] = (ParseTime(f[1]), ct);
                }
            }
            else if (type is "21" or "22")
            {
                var f = raw.Split('|');
                if (f.Length < 47) continue;

                names[f[2]] = f[3];
                var source = f[3];
                var target = f[6];

                var ownedByPlayer = false;
                if (!players.Contains(source) && ownerOf.TryGetValue(f[2], out var owner) && names.TryGetValue(owner, out var ownerName)
                    && players.Contains(ownerName))
                {
                    source = ownerName;
                    ownedByPlayer = true;
                }
                var seq = f[44].TrimStart('0');
                var at = ParseTime(f[1]);

                if (players.Contains(source) && players.Contains("Limit Break") && IsLimitBreak(f[4])) source = "Limit Break";

                var fromEnemy = IsEnemy(f[2]) && !ownedByPlayer;
                var byPlayer = !fromEnemy && players.Contains(source);
                var onPlayer = fromEnemy && !IsEnemy(target) && players.Contains(f[7]);
                if (!byPlayer && !onPlayer) continue;

                var tMaxHp = ParseLong(f[25]);
                if (tMaxHp > 0) maxHpNow[target] = tMaxHp;
                var sMaxHp = ParseLong(f[35]);
                if (sMaxHp > 0) maxHpNow[f[2]] = sMaxHp;

                if (onPlayer && f[5].Length > 0
                    && !f[5].Equals("attack", StringComparison.OrdinalIgnoreCase)
                    && !f[5].StartsWith("unknown_", StringComparison.OrdinalIgnoreCase))
                {
                    lastEnemyAction[(f[7], f[2])] = (at, f[5]);
                    lastEnemyActionByName[(f[7], f[3])] = (at, f[5]);
                    lastEnemyActionAny[f[7]] = (at, f[5], f[3]);
                }

                if (byPlayer && f[5] == "Superbolide" && target == f[2])
                {
                    var hpBefore = hpNow.TryGetValue(target, out var known) ? known : ParseLong(f[24]);
                    var line = TakenLine(source, f[4], f[5]);
                    line.Direct += Math.Max(0, hpBefore - 1);
                    line.Raw = line.Direct;
                    line.Hits++;
                }

                if (byPlayer && f[5] != "attack")
                {
                    if (!used.TryGetValue(source, out var mine)) used[source] = mine = new HashSet<string>(StringComparer.Ordinal);
                    mine.Add(f[5]);

                    if (f[45] is "0" or "00")
                    {
                        if (KardiaTriggers.Contains(f[5]))
                            kardiaCasts.Add(new KardiaCast { Source = source, At = at });

                        if (source != "Limit Break" && TryGetGcd(f[4], out var gcdInfo))
                        {
                            var castStart = at;
                            if (castStarts.Remove((source, f[4]), out var cs))
                            {
                                var elapsed = (at - cs.At).TotalSeconds;
                                var maxExpected = Math.Max(cs.CastSec, gcdInfo.CastSec) + 1.5;
                                if (elapsed >= 0.05 && elapsed <= maxExpected)
                                    castStart = cs.At;
                            }

                            if (!gcdCasts.TryGetValue(source, out var gList))
                                gcdCasts[source] = gList = new List<(DateTime, DateTime, float, float)>();
                            gList.Add((castStart, at, gcdInfo.CastSec, gcdInfo.RecastSec));
                        }

                        if (MitBuffs.ActionToMitName(f[5]) is { } mitCastName)
                            LineFor(Kind.Mitigation, source, mitCastName).Casts++;
                    }
                }

                var sawDamage = false;
                var sawHeal = false;

                for (var p = 0; p < 8; p++)
                {
                    var flagText = f[8 + (2 * p)];
                    if (flagText.Length == 0) continue;

                    var flags = ParseHex(flagText);
                    var kind = flags & 0xFF;

                    if (kind is 0x03 or 0x05 or 0x06 && !sawDamage)
                    {
                        sawDamage = true;
                        var pend = new Pending
                        {
                            Amount = Unscramble(f[9 + (2 * p)]),
                            Crit = (flags & 0x2000) != 0,
                            DirectHit = (flags & 0x4000) != 0,
                            At = at,
                        };

                        if (byPlayer && IsEnemy(target))
                        {
                            pend.Kind = Kind.Damage;
                            pend.Line = LineFor(Kind.Damage, source, f[5]);
                            pend.SourceName = source;
                            pend.TargetName = f[7];
                            if (source != "Limit Break")
                            {
                                pend.Attacker = source;
                                var notAuto = !f[5].Equals("attack", StringComparison.OrdinalIgnoreCase);
                                var hasSelf = notAuto && selfGuarantee.TryGetValue(f[2], out var sg) ? sg : null;
                                pend.GuaranteedCrit = RdpsBuffs.GuaranteedCritActions.Contains(f[5])
                                    || (hasSelf is not null && hasSelf.Overlaps(RdpsBuffs.GuaranteedCritSelfStatus));
                                pend.GuaranteedDh = RdpsBuffs.GuaranteedDhActions.Contains(f[5])
                                    || (hasSelf is not null && hasSelf.Overlaps(RdpsBuffs.GuaranteedDhSelfStatus));
                                pend.ExternalBuffs = SnapshotExternalBuffs(f[2], source, target, at);
                            }

                            if (isDummy)
                            {

                                var line = pend.Line;
                                line.Hits++;
                                if (pend.Crit) line.Crits++;
                                if (pend.DirectHit) line.DirectHits++;
                                line.Raw += pend.Amount;
                                line.Direct += pend.Amount;
                                if (pend.Amount > line.MaxHit) line.MaxHit = pend.Amount;
                                first ??= at;
                                last = at;
                                partyEnemyHits.Add(at);
                                if (pend.Attacker.Length > 0)
                                {
                                    rdps.RecordHit(pend.Attacker, pend.Amount, pend.Crit, pend.DirectHit, pend.GuaranteedCrit, pend.GuaranteedDh, pend.ExternalBuffs);
                                    damageEvents.Add((at, pend.Attacker, pend.Amount));
                                    if (pend.TargetName.Length > 0)
                                    {
                                        var tk = (pend.Attacker, pend.TargetName);
                                        var prevT = targetTotals.GetValueOrDefault(tk);
                                        targetTotals[tk] = (prevT.Damage + pend.Amount, prevT.Hits + 1);
                                    }
                                }
                            }
                            else
                            {
                                Hold(target, seq, pend);
                            }
                        }
                        else if (onPlayer)
                        {
                            pend.Kind = Kind.Taken;
                            pend.Line = TakenLine(f[7], f[4], f[5]);
                            pend.SourceName = f[3];
                            pend.TargetName = f[7];
                            pend.HpBefore = ParseLong(f[24]);
                            pend.DamageKind = GetDamageKind(f[4]);
                            pend.ActiveMits = SnapshotMits(target, f[2], at);
                            Hold(target, seq, pend);
                        }
                    }
                    else if (kind == 0x04 && byPlayer && !sawHeal)
                    {
                        sawHeal = true;

                        var healed = IsEnemy(target) ? f[2] : target;
                        var before = healed == f[2] ? ParseLong(f[34]) : ParseLong(f[24]);

                        var line = LineFor(Kind.Heal, source, f[5]);

                        if (!IsEnemy(target) && f[45] is "0" or "00") line.Casts++;

                        var healAmount = Unscramble(f[9 + (2 * p)]);

                        line.Hits++;
                        line.Raw += healAmount;

                        if ((flags & 0x200000) != 0) line.Crits++;

                        Hold(healed, seq, new Pending
                        {
                            Kind = Kind.Heal,
                            Line = line,
                            SourceName = source,
                            TargetName = healed == f[2] ? source : f[7],
                            Amount = healAmount,
                            HpBefore = before,
                            At = at,
                        });
                    }
                }

                if (byPlayer && sawDamage && IsEnemy(target) && f[45] is "0" or "00") LineFor(Kind.Damage, source, f[5]).Casts++;

                if (byPlayer && !sawHeal && HotPotency.ByStatus.ContainsKey(f[5]) && f[45] is "0" or "00")
                    LineFor(Kind.Heal, source, f[5]).Casts++;
            }
            else if (type is "37")
            {

                var f = raw.Split('|', 11);
                if (f.Length < 7) continue;

                var after = ParseLong(f[5]);
                var hasAfter = f[5].Length > 0;
                var rawMaxHp = ParseLong(f[6]);
                if (rawMaxHp > 0) maxHpNow[f[2]] = rawMaxHp;
                var knownMaxHp = maxHpNow.TryGetValue(f[2], out var cachedMax) ? cachedMax : rawMaxHp;
                var tookHit = false;
                List<Pending>? confirmedHits = null;

                if (pending.Remove((f[2], f[4].TrimStart('0')), out var held))
                {
                    confirmedHits = held;
                    tookHit = held.Exists(h => h.Kind == Kind.Taken);

                    var confirmed = ParseTime(f[1]);

                    foreach (var hit in held)
                    {
                        var line = hit.Line;

                        if (hit.Kind != Kind.Heal)
                        {
                            line.Hits++;
                            if (hit.Crit) line.Crits++;
                            if (hit.DirectHit) line.DirectHits++;
                        }

                        if (hit.Kind == Kind.Heal)
                        {
                            var before = hpNow.TryGetValue(f[2], out var known) ? known : hit.HpBefore;
                            var eff = hasAfter ? Math.Clamp(after - before, 0, hit.Amount)
                                    : knownMaxHp > 0 ? Math.Clamp(knownMaxHp - before, 0, hit.Amount)
                                    : hit.Amount;
                            line.Direct += eff;
                            var hpAfter = hasAfter ? after : Math.Min(knownMaxHp > 0 ? knownMaxHp : long.MaxValue, before + eff);
                            if (!hasAfter) hpNow[f[2]] = hpAfter;
                            if (eff > 0 && !IsEnemy(f[2]) && names.TryGetValue(f[2], out var pRec) && players.Contains(pRec))
                            {
                                if (!recentRecap.TryGetValue(pRec, out var evs)) recentRecap[pRec] = evs = new List<RecapEvent>();
                                evs.Add(new RecapEvent(confirmed, true, line.Name, hit.SourceName, eff, hpAfter, knownMaxHp, string.Empty));
                                evs.RemoveAll(e => (confirmed - e.At).TotalSeconds > 15.0);
                            }
                        }
                        else
                        {
                            line.Raw += hit.Amount;
                            line.Direct += hit.Amount;
                            if (hit.Amount > line.MaxHit) line.MaxHit = hit.Amount;

                            if (hit.Kind == Kind.Taken && hit.Amount > 0 && !IsEnemy(f[2]) && names.TryGetValue(f[2], out var pRec) && players.Contains(pRec))
                            {
                                var before = hpNow.TryGetValue(f[2], out var known) ? known : hit.HpBefore;
                                var hpAfter = hasAfter ? after : Math.Max(0, before - hit.Amount);
                                if (!hasAfter) hpNow[f[2]] = hpAfter;
                                if (!recentRecap.TryGetValue(pRec, out var evs)) recentRecap[pRec] = evs = new List<RecapEvent>();
                                var mitNames = hit.ActiveMits is { Count: > 0 }
                                    ? string.Join(", ", hit.ActiveMits.Select(m => m.Name).Distinct())
                                    : string.Empty;
                                evs.Add(new RecapEvent(confirmed, false, line.Name, hit.SourceName, hit.Amount, hpAfter, knownMaxHp, mitNames));
                                evs.RemoveAll(e => (confirmed - e.At).TotalSeconds > 15.0);
                            }
                        }

                        if (hit.Kind == Kind.Damage)
                        {
                            first ??= hit.At;
                            last = confirmed;
                            partyEnemyHits.Add(hit.At);
                            if (hit.Attacker.Length > 0)
                            {
                                rdps.RecordHit(hit.Attacker, hit.Amount, hit.Crit, hit.DirectHit, hit.GuaranteedCrit, hit.GuaranteedDh, hit.ExternalBuffs);
                                damageEvents.Add((hit.At, hit.Attacker, hit.Amount));
                                if (hit.TargetName.Length > 0)
                                {
                                    var tk = (hit.Attacker, hit.TargetName);
                                    var prevT = targetTotals.GetValueOrDefault(tk);
                                    targetTotals[tk] = (prevT.Damage + hit.Amount, prevT.Hits + 1);
                                }
                            }
                        }
                    }
                }

                if (f[5].Length > 0) hpNow[f[2]] = after;
                if (after > 0 && names.TryGetValue(f[2], out var aliveName)) deadAtEnd.Remove(aliveName);
                if (f[5] == "0" && IsEnemy(f[2])) zeroed.Add(f[2]);

                var absorbed = 0d;
                if (!IsEnemy(f[2]) && f.Length > 9 && int.TryParse(f[9], out var shieldNow))
                    absorbed = ShieldReading(f[2], shieldNow, ParseLong(f[6]), ParseTime(f[1]), tookHit);

                if (confirmedHits is not null)
                {
                    foreach (var hit in confirmedHits)
                    {
                        if (hit.Kind != Kind.Taken || hit.ActiveMits is not { Count: > 0 }) continue;
                        MitBuffs.CreditHit(hit.Amount + absorbed, hit.DamageKind, hit.ActiveMits, (src, mitName, prevented) =>
                        {
                            var ml = LineFor(Kind.Mitigation, src, mitName);
                            ml.Direct += (long)Math.Round(prevented);
                            ml.Raw = ml.Direct;
                            ml.Hits++;
                        });
                    }
                }
            }
            else if (type is "38")
            {
                var f = raw.Split('|', 11);
                if (f.Length > 9 && !IsEnemy(f[2]) && int.TryParse(f[9], out var shieldNow))
                    ShieldReading(f[2], shieldNow, ParseLong(f[6]), ParseTime(f[1]), absorbedHit: false);
            }
            else if (type is "25")
            {
                var f = raw.Split('|', 6);
                if (f.Length < 4) continue;

                var died = ParseTime(f[1]);
                if (!IsEnemy(f[2]))
                {
                    if (players.Contains(f[3]))
                    {
                        playerDeaths.Add((died, f[3]));
                        deadAtEnd.Add(f[3]);
                        var snapEvents = recentRecap.TryGetValue(f[3], out var evs)
                            ? evs.Where(e => (died - e.At).TotalSeconds <= 15.0).TakeLast(18).ToList()
                            : new List<RecapEvent>();
                        var lethal = snapEvents.LastOrDefault(e => !e.IsHeal);
                        if (!rawRecaps.TryGetValue(f[3], out var rlist)) rawRecaps[f[3]] = rlist = new();
                        rlist.Add((died, lethal.Ability ?? "Unknown", lethal.Source ?? string.Empty, snapEvents));
                    }
                    continue;
                }

                if (zeroed.Contains(f[2])) continue;
                foreach (var key in new List<(string Target, string Seq)>(pending.Keys))
                {
                    if (key.Target != f[2]) continue;

                    foreach (var hit in pending[key])
                    {
                        if (hit.Kind != Kind.Damage || (died - hit.At).TotalSeconds > 10) continue;

                        var line = hit.Line;
                        line.Hits++;
                        if (hit.Crit) line.Crits++;
                        if (hit.DirectHit) line.DirectHits++;
                        line.Raw += hit.Amount;
                        line.Direct += hit.Amount;
                        if (hit.Amount > line.MaxHit) line.MaxHit = hit.Amount;
                        first ??= hit.At;
                        last = died;
                        if (hit.Attacker.Length > 0)
                            rdps.RecordHit(hit.Attacker, hit.Amount, hit.Crit, hit.DirectHit, hit.GuaranteedCrit, hit.GuaranteedDh, hit.ExternalBuffs);
                    }

                    pending.Remove(key);
                }
            }
            else if (type is "39")
            {
                var f = raw.Split('|', 7);
                if (f.Length >= 5 && f[4].Length > 0) hpNow[f[2]] = ParseLong(f[4]);
                if (f.Length >= 6 && ParseLong(f[5]) is > 0 and var m39) maxHpNow[f[2]] = m39;
            }
            else if (type is "26" or "30")
            {
                var f = raw.Split('|', 11);
                if (f.Length < 9) continue;

                var status = f[3];
                var statusHex = f[2].TrimStart('0');
                statusNames[statusHex] = status;
                var source = f[6];
                if (!players.Contains(source) && ownerOf.TryGetValue(f[5], out var statusOwner)
                    && names.TryGetValue(statusOwner, out var statusOwnerName) && players.Contains(statusOwnerName))
                    source = statusOwnerName;
                var target = f[7];
                var key = (target, status, source);
                var isDot = DotPotency.ByStatus.ContainsKey(status);
                var isHot = HotPotency.ByStatus.ContainsKey(status);

                var when = ParseTime(f[1]);
                var mineStatus = players.Contains(source);

                if (type is "26" && statusHex is "1A2" or "2B" or "2C" && players.Contains(f[8]))
                {
                    deadAtEnd.Remove(f[8]);
                    lastRez = when;
                }

                if (players.Contains(f[8]) && status is "Damage Down" or "Vulnerability Up")
                {
                    var mKey = (f[8], status);
                    if (type is "30")
                    {
                        activeMistakes.Remove(mKey);
                    }
                    else
                    {
                        var dur = double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var dM) ? dM : 0;
                        var isMistake = (status == "Damage Down" && dur >= 15.0)
                                     || (status == "Vulnerability Up" && dur >= 30.0);
                        if (isMistake)
                        {
                            var stacks = f.Length > 9 && int.TryParse(f[9], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var st) && st > 0 ? st : 1;
                            var causeAbility = string.Empty;
                            var causeSource = source;
                            var hasFreshHit = false;
                            if (lastEnemyAction.TryGetValue((f[8], f[5]), out var hitById) && Math.Abs((when - hitById.At).TotalSeconds) <= 2.5)
                            {
                                causeAbility = hitById.Ability;
                                hasFreshHit = true;
                            }
                            else if (lastEnemyActionByName.TryGetValue((f[8], source), out var hitBySrc) && Math.Abs((when - hitBySrc.At).TotalSeconds) <= 2.5)
                            {
                                causeAbility = hitBySrc.Ability;
                                hasFreshHit = true;
                            }
                            else if (lastEnemyActionAny.TryGetValue(f[8], out var hitAny) && Math.Abs((when - hitAny.At).TotalSeconds) <= 2.5)
                            {
                                causeAbility = hitAny.Ability;
                                if (string.IsNullOrEmpty(causeSource)) causeSource = hitAny.Source;
                                hasFreshHit = true;
                            }

                            var isNew = false;
                            if (!activeMistakes.TryGetValue(mKey, out var active) || when >= active.ExpiresAt)
                            {
                                isNew = true;
                            }
                            else if (status == "Vulnerability Up")
                            {

                                isNew = stacks > active.Stacks
                                     || (stacks >= 16 && hasFreshHit && (when - active.LastAt).TotalSeconds >= 2.0);
                            }
                            else
                            {

                                isNew = hasFreshHit && (when - active.LastAt).TotalSeconds >= 1.5;
                            }

                            if (isNew)
                            {
                                if (!rawMistakes.TryGetValue(f[8], out var mlist))
                                    rawMistakes[f[8]] = mlist = new List<(DateTime, string, string, string, int)>();
                                mlist.Add((when, status, causeAbility, causeSource, stacks));
                                activeMistakes[mKey] = (when, when.AddSeconds(dur), stacks);
                            }
                            else
                            {

                                activeMistakes[mKey] = (active.LastAt, when.AddSeconds(dur), Math.Max(active.Stacks, stacks));
                            }
                        }
                    }
                }

                if (statusHex.Length > 0)
                {
                    if (mineStatus && RdpsBuffs.ByStatusId.TryGetValue(statusHex, out var bspec))
                    {
                        var map = bspec.OnTarget ? targetDebuffs : allyBuffs;
                        if (type is "26")
                        {
                            var dur = double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var d0) && d0 > 0 ? d0 : 0;
                            var exp = dur > 0 ? when.AddSeconds(dur + 0.5) : DateTime.MaxValue;
                            var flat = RdpsBuffs.ResolveFlatPct(bspec, f.Length > 9 ? f[9] : string.Empty);

                            if (!map.TryGetValue(target, out var blist))
                                map[target] = blist = new List<TimedBuff>(2);
                            blist.RemoveAll(b => b.StatusHex.Equals(statusHex, StringComparison.OrdinalIgnoreCase) && b.Source == source);
                            blist.Add(new TimedBuff
                            {
                                StatusHex = statusHex,
                                Source = source,
                                Name = bspec.Name,
                                FlatPct = flat,
                                CritPct = bspec.CritPct,
                                DirectHitPct = bspec.DirectHitPct,
                                ExpiresAt = exp,
                            });
                        }
                        else if (map.TryGetValue(target, out var blist))
                        {
                            blist.RemoveAll(b => b.StatusHex.Equals(statusHex, StringComparison.OrdinalIgnoreCase) && b.Source == source);
                        }
                    }

                    if (mineStatus && MitBuffs.ByStatusId.TryGetValue(statusHex, out var mspec))
                    {
                        var mmap = mspec.OnEnemy ? enemyMits : allyMits;
                        if (type is "26")
                        {
                            var dur = double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var d1) && d1 > 0 ? d1 : 0;
                            var exp = dur > 0 ? when.AddSeconds(dur + 0.5) : DateTime.MaxValue;
                            if (!mmap.TryGetValue(target, out var mlist))
                                mmap[target] = mlist = new List<TimedMit>(2);
                            mlist.RemoveAll(m => m.StatusHex.Equals(statusHex, StringComparison.OrdinalIgnoreCase) && m.Source == source);
                            mlist.Add(new TimedMit
                            {
                                StatusHex = statusHex,
                                Source = source,
                                Name = mspec.Name,
                                PhysPct = mspec.PhysPct,
                                MagPct = mspec.MagPct,
                                ExpiresAt = exp,
                            });
                        }
                        else if (mmap.TryGetValue(target, out var mlist))
                        {
                            mlist.RemoveAll(m => m.StatusHex.Equals(statusHex, StringComparison.OrdinalIgnoreCase) && m.Source == source);
                        }
                    }

                    if (RdpsBuffs.GuaranteedCritSelfStatus.Contains(statusHex) || RdpsBuffs.GuaranteedDhSelfStatus.Contains(statusHex))
                    {
                        if (type is "26")
                        {
                            if (!selfGuarantee.TryGetValue(target, out var sg))
                                selfGuarantee[target] = sg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            sg.Add(statusHex);
                        }
                        else if (selfGuarantee.TryGetValue(target, out var sg))
                        {
                            sg.Remove(statusHex);
                        }
                    }
                }

                if (mineStatus && statusHex.Length > 0)
                {
                    if (type is "26")
                    {
                        if (!groundActive.TryGetValue(statusHex, out var glist))
                            groundActive[statusHex] = glist = new List<GroundEntry>();
                        glist.RemoveAll(g => g.Source == source);
                        glist.Add(new GroundEntry { Source = source, AppliedAt = when });

                        if (statusHex.Equals("A2D", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!kardionOn.TryGetValue(target, out var sages))
                                kardionOn[target] = sages = new HashSet<string>(StringComparer.Ordinal);
                            sages.Add(source);
                        }
                    }
                    else
                    {
                        if (groundActive.TryGetValue(statusHex, out var glist))
                            glist.RemoveAll(g => g.Source == source);

                        if (statusHex.Equals("A2D", StringComparison.OrdinalIgnoreCase) && kardionOn.TryGetValue(target, out var sages))
                            sages.Remove(source);
                    }
                }

                if (ShieldStatus.Is(f[2], status) && !IsEnemy(target))
                {
                    if (type is "26")
                    {

                        if (shieldRise.Remove(target, out var rise) && (when - rise.At).TotalSeconds <= 0.6)
                        {
                            PlaceShield(target, source, status, rise.Amount);
                        }
                        else
                        {
                            if (!shieldWaiting.TryGetValue(target, out var waiting)) shieldWaiting[target] = waiting = new List<(string, string)>();
                            waiting.Add((source, status));
                        }
                    }
                    else if (shields.TryGetValue(target, out var list))
                    {
                        foreach (var app in list)
                        {
                            if (app.Source != source || app.Status != status || !app.Up) continue;
                            app.Left = 0;
                            app.Up = false;
                        }
                    }
                }

                if (type is "26")
                {
                    if (mineStatus)
                    {

                        if (!actionOf.ContainsKey((source, status)) && used.TryGetValue(source, out var mine)
                            && ActionFor(status, mine) is { } action)
                            actionOf[(source, status)] = action;

                        var slot = (source, Label(source, status), status);
                        if (!spans.TryGetValue(slot, out var list)) spans[slot] = list = new List<(DateTime, DateTime)>();

                        var lasts = double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 0;
                        var ends = lasts > 0 ? when.AddSeconds(lasts) : DateTime.MaxValue;

                        if (open.TryGetValue(key, out var was) && was.Index < spans[was.Slot].Count)
                        {
                            var span = spans[was.Slot][was.Index];
                            if (span.End > when) spans[was.Slot][was.Index] = (span.Start, when);
                        }

                        open[key] = (slot, list.Count);
                        list.Add((when, ends));
                    }

                    applied[key] = when;

                    if (isDot || isHot)
                    {
                        var lasts = double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var dur) && dur > 0 ? dur : 0;
                        expires[(target, source, status)] = lasts > 0 ? when.AddSeconds(lasts) : DateTime.MaxValue;
                        tickState[(target, source, status)] = (DateTime.MinValue, 0);
                        if (isDot && mineStatus)
                            dotBuffs[(target, source, status)] = SnapshotExternalBuffs(f[5], source, target, when);
                    }

                    if (isDot) Track(activeDots, target, source, status, add: true);
                    if (isHot) Track(activeHots, target, source, status, add: true);
                }
                else
                {
                    applied.Remove(key);

                    if (open.Remove(key, out var was) && spans.TryGetValue(was.Slot, out var list) && was.Index < list.Count)
                    {
                        var span = list[was.Index];
                        if (span.End > when) list[was.Index] = (span.Start, when);
                    }

                    if (isDot) Track(activeDots, target, source, status, add: false);
                    if (isHot) Track(activeHots, target, source, status, add: false);
                }
            }
            else if (type is "24")
            {
                var f = raw.Split('|', 19);
                if (f.Length < 18) continue;

                var target = f[2];
                var amount = ParseHex(f[6]);
                var dot = f[4] == "DoT";

                var tickMaxHp = ParseLong(f[8]);
                if (tickMaxHp > 0) maxHpNow[target] = tickMaxHp;
                var effective = dot ? amount : Math.Clamp(tickMaxHp - ParseLong(f[7]), 0, amount);
                hpNow[target] = ParseLong(f[7]) + (dot ? -amount : effective);

                var tickStatusHex = f[5].TrimStart('0');
                if (f[5] != "0" && statusNames.TryGetValue(tickStatusHex, out var named))
                {
                    var caster = names.GetValueOrDefault(f[17], string.Empty);
                    if (!players.Contains(caster) && ownerOf.TryGetValue(f[17], out var tickOwner)
                        && names.TryGetValue(tickOwner, out var tickOwnerName) && players.Contains(tickOwnerName))
                        caster = tickOwnerName;
                    tickingAlone.Add(named);

                    if (!players.Contains(caster))
                    {
                        var tickAt = ParseTime(f[1]);
                        if (tickStatusHex.Equals("A2C", StringComparison.OrdinalIgnoreCase)
                            && kardionOn.TryGetValue(target, out var sages) && sages.Count > 0)
                        {
                            KardiaCast? match = null;
                            foreach (var kc in kardiaCasts)
                            {
                                if (kc.Used || !sages.Contains(kc.Source)) continue;
                                var age = (tickAt - kc.At).TotalMilliseconds;
                                if (age is >= -100.0 and < 3000.0)
                                {
                                    match = kc;
                                    break;
                                }
                            }
                            if (match is not null)
                            {
                                match.Used = true;
                                caster = match.Source;
                            }
                        }
                        else if (groundActive.TryGetValue(tickStatusHex, out var glist) && glist.Count > 0)
                        {
                            GroundEntry? best = null;
                            var bestWait = double.MinValue;
                            foreach (var g in glist)
                            {
                                var refTime = g.LastTickAt == DateTime.MinValue ? g.AppliedAt.AddSeconds(-3.0) : g.LastTickAt;
                                var wait = (tickAt - refTime).TotalMilliseconds;
                                if (wait > bestWait)
                                {
                                    bestWait = wait;
                                    best = g;
                                }
                            }
                            if (best is not null)
                            {
                                best.LastTickAt = tickAt;
                                caster = best.Source;
                            }
                        }
                    }

                    if (players.Contains(caster) && (dot ? IsEnemy(target) : !IsEnemy(target)))
                    {
                        var line = LineFor(dot ? Kind.Damage : Kind.Heal, caster, Label(caster, named));
                        line.TickRaw += amount;
                        line.TickAmount += effective;
                        line.Ticks++;
                    }
                    else if (dot && players.Contains(f[3]))
                    {
                        var line = TakenLine(f[3], "dot" + f[5], named);
                        line.Direct += amount;
                        line.Raw += amount;
                        line.Hits++;
                    }

                    continue;
                }

                if (dot)
                {
                    if (IsEnemy(target))
                    {
                        if (activeDots.TryGetValue(target, out var on))
                        {
                            var ready = EligibleTicks(target, on, f[1], DotPotency.MaxTicks);
                            if (ready.Count > 0)
                            {
                                var withBuffs = new List<(string, string, List<ActiveBuff>?)>(ready.Count);
                                foreach (var (src, st) in ready)
                                    withBuffs.Add((src, st, dotBuffs.GetValueOrDefault((target, src, st))));
                                dots.Add(new TickRow { Active = withBuffs, Amount = amount, Effective = amount });
                            }
                        }
                    }
                    else if (players.Contains(f[3]))
                    {
                        var line = TakenLine(f[3], "dot", "Damage over time");
                        line.Direct += amount;
                        line.Raw += amount;
                        line.Hits++;
                    }
                }
                else if (f[4] == "HoT" && !IsEnemy(target))
                {
                    if (activeHots.TryGetValue(target, out var on))
                    {
                        var ready = EligibleTicks(target, on, f[1], HotPotency.MaxTicks);
                        if (ready.Count > 0)
                        {
                            var noBuffs = new List<(string, string, List<ActiveBuff>?)>(ready.Count);
                            foreach (var (src, st) in ready) noBuffs.Add((src, st, null));
                            hots.Add(new TickRow { Active = noBuffs, Amount = amount, Effective = effective });
                        }
                    }
                }
            }
        }

        var uptime = new Dictionary<(string Source, string Label), double>();
        var fightStart = first ?? last;

        foreach (var group in GroupSpans(spans))
        {
            var ((source, label), byStatus) = group;

            var list = byStatus.TryGetValue(label, out var own) ? own : byStatus.Values.SelectMany(x => x).ToList();
            list.Sort((x, y) => x.Start.CompareTo(y.Start));

            var total = 0d;
            DateTime runStart = default, runEnd = default;
            var running = false;

            foreach (var (a0, b0) in list)
            {

                var a = a0 < fightStart ? fightStart : a0;
                var b = b0 > last ? last : b0;
                if (b <= a) continue;

                if (!running || a > runEnd)
                {
                    if (running) total += (runEnd - runStart).TotalSeconds;
                    runStart = a;
                    runEnd = b;
                    running = true;
                }
                else if (b > runEnd)
                {
                    runEnd = b;
                }
            }

            if (running) total += (runEnd - runStart).TotalSeconds;
            uptime[(source, label)] = total;
        }

        foreach (var tick in dots) tick.Active.RemoveAll(a => tickingAlone.Contains(a.Status));
        foreach (var tick in hots) tick.Active.RemoveAll(a => tickingAlone.Contains(a.Status));
        dots.RemoveAll(t => t.Active.Count == 0);
        hots.RemoveAll(t => t.Active.Count == 0);

        SplitTicks(dots, DotPotency.ByStatus, players, (p, st) => LineFor(Kind.Damage, p, Label(p, st)),
                   (p, dmg, buffs) => rdps.RecordDotTick(p, dmg, buffs));
        SplitTicks(hots, HotPotency.ByStatus, players, (p, st) => LineFor(Kind.Heal, p, Label(p, st)));

        result.Seconds = first is { } start ? Math.Max(1, (last - start).TotalSeconds) : 0;

        foreach (var ((kind, player, ability), line) in tables)
        {
            if (kind != Kind.Taken && uptime.TryGetValue((player, ability), out var seconds)) line.Uptime = seconds;

            if (line.Hits == 0 && line.Ticks == 0 && line.Absorbed <= 0 && !(kind == Kind.Mitigation && line.Casts > 0)) continue;
            if (kind == Kind.Heal && line.Amount <= 0 && line.Raw <= 0) continue;

            if (kind == Kind.Taken && line.Amount <= 0) continue;

            var table = kind switch
            {
                Kind.Damage => result.Damage,
                Kind.Heal => result.Healing,
                Kind.Mitigation => result.Mitigation,
                _ => result.Taken,
            };
            if (!table.TryGetValue(player, out var list)) table[player] = list = new List<AbilityLine>();
            list.Add(line);
        }

        foreach (var table in new[] { result.Damage, result.Healing, result.Taken, result.Mitigation })
            foreach (var list in table.Values)
                list.Sort((a, b) => b.Amount.CompareTo(a.Amount));

        result.Rdps = rdps.Compute(result.Damage);
        foreach (var ((pName, tName), (tDmg, tHits)) in targetTotals)
        {
            if (tDmg <= 0) continue;
            if (!result.TargetSplits.TryGetValue(pName, out var tlist)) result.TargetSplits[pName] = tlist = new List<TargetSplit>();
            tlist.Add(new TargetSplit(tName, tDmg, tHits));
        }
        foreach (var tlist in result.TargetSplits.Values)
            tlist.Sort((a, b) => b.Damage.CompareTo(a.Damage));

        if (first is { } fStart && result.Seconds > 0)
        {
            result.GcdUptime = ComputeGcdUptime(gcdCasts, partyEnemyHits, fStart, last);
            ClassifyDeaths(result, playerDeaths, deadAtEnd, players.Count, lastRez, fStart, last);

            foreach (var (pName, rlist) in rawRecaps)
            {
                var outList = new List<DeathRecap>(rlist.Count);
                foreach (var (atD, blow, killer, evs) in rlist)
                    outList.Add(new DeathRecap(atD > fStart ? atD - fStart : TimeSpan.Zero, blow, killer, evs));
                result.DeathRecaps[pName] = outList;
            }

            foreach (var (pName, mlist) in rawMistakes)
            {
                var outList = new List<MistakeEvent>(mlist.Count);
                foreach (var (atM, kind, ab, src, stacks) in mlist)
                    outList.Add(new MistakeEvent(atM > fStart ? atM - fStart : TimeSpan.Zero, kind, ab, src, stacks));
                result.Mistakes[pName] = outList;
            }

            var binSec = FightAbilities.TimelineBinSeconds;
            var binCount = Math.Clamp((int)Math.Ceiling(result.Seconds / binSec), 1, 360);
            result.RaidTimeline = new double[binCount];
            foreach (var (evAt, evPlayer, evAmt) in damageEvents)
            {
                var idx = Math.Clamp((int)((evAt - fStart).TotalSeconds / binSec), 0, binCount - 1);
                result.RaidTimeline[idx] += evAmt;
                if (!result.PlayerTimelines.TryGetValue(evPlayer, out var pBins))
                    result.PlayerTimelines[evPlayer] = pBins = new double[binCount];
                pBins[idx] += evAmt;
            }
            for (var i = 0; i < binCount; i++)
            {
                var width = i == binCount - 1 ? Math.Max(1.0, result.Seconds - i * binSec) : binSec;
                result.RaidTimeline[i] /= width;
                foreach (var pBins in result.PlayerTimelines.Values)
                    pBins[i] /= width;
            }
        }

        if (recorded.Count > 0 || fight.RecordingFile.Length > 0)
            result.Recording = $"recording: {recorded.Count} readings, {recordingRises} rises the log hadn't shown yet, {ownerOf.Count} owners known";

        if (result.Damage.Count == 0 && result.Healing.Count == 0 && result.Taken.Count == 0)
            result.Problem = "Nothing from this fight was found in the log.";

        return result;
    }

    private static Dictionary<(string Source, string Label), Dictionary<string, List<(DateTime Start, DateTime End)>>> GroupSpans(
        Dictionary<(string Source, string Label, string Status), List<(DateTime Start, DateTime End)>> spans)
    {
        var grouped = new Dictionary<(string, string), Dictionary<string, List<(DateTime, DateTime)>>>();

        foreach (var ((source, label, status), list) in spans)
        {
            if (!grouped.TryGetValue((source, label), out var byStatus)) grouped[(source, label)] = byStatus = new Dictionary<string, List<(DateTime, DateTime)>>(StringComparer.Ordinal);
            byStatus[status] = list;
        }

        return grouped;
    }

    private static string? ActionFor(string status, HashSet<string> actions)
    {
        if (actions.Contains(status)) return status;

        string? best = null;
        var bestLength = 3;

        foreach (var action in actions)
        {
            var n = 0;
            var limit = Math.Min(action.Length, status.Length);
            while (n < limit && char.ToLowerInvariant(action[n]) == char.ToLowerInvariant(status[n])) n++;

            var whole = n == limit;
            var midWord = n > 0 && n < limit && action[n - 1] != ' ' && status[n - 1] != ' ';
            if (!whole && !midWord) continue;

            if (n > bestLength)
            {
                best = action;
                bestLength = n;
            }
        }

        return best;
    }

    private static void Track(Dictionary<string, List<(string Source, string Status)>> active, string target, string source, string status, bool add)
    {
        if (!active.TryGetValue(target, out var on))
        {
            if (!add) return;
            active[target] = on = new List<(string, string)>();
        }

        on.RemoveAll(a => a.Source == source && a.Status == status);
        if (add) on.Add((source, status));
    }

    private static void SplitTicks(List<TickRow> ticks, Dictionary<string, int> potency, HashSet<string> players,
                                   Func<string, string, AbilityLine> lineFor,
                                   Action<string, double, List<ActiveBuff>?>? onTick = null)
    {
        if (ticks.Count == 0) return;

        var sources = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tick in ticks)
            foreach (var (source, _, _) in tick.Active)
                sources.TryAdd(source, sources.Count);

        var n = sources.Count;
        var gram = new double[n, n];
        var rhs = new double[n];
        var row = new double[n];

        foreach (var tick in ticks)
        {
            Array.Clear(row);
            foreach (var (source, status, _) in tick.Active) row[sources[source]] += potency[status];

            for (var i = 0; i < n; i++)
            {
                if (row[i] == 0) continue;
                rhs[i] += row[i] * tick.Amount;
                for (var j = 0; j < n; j++) gram[i, j] += row[i] * row[j];
            }
        }

        var k = new double[n];
        for (var i = 0; i < n; i++) k[i] = gram[i, i] > 0 ? Math.Max(0, rhs[i] / gram[i, i]) : 0;

        for (var pass = 0; pass < 300; pass++)
        {
            for (var i = 0; i < n; i++)
            {
                if (gram[i, i] <= 0) continue;

                var dot = 0d;
                for (var j = 0; j < n; j++) dot += gram[i, j] * k[j];

                k[i] = Math.Max(0, k[i] + ((rhs[i] - dot) / gram[i, i]));
            }
        }

        foreach (var tick in ticks)
        {
            var total = 0d;
            foreach (var (source, status, _) in tick.Active) total += potency[status] * k[sources[source]];

            foreach (var (source, status, buffs) in tick.Active)
            {
                if (!players.Contains(source)) continue;

                var value = potency[status] * k[sources[source]];
                var part = total > 0 ? value / total : 1.0 / tick.Active.Count;

                var line = lineFor(source, status);
                var tickEff = tick.Effective * part;
                line.TickRaw += tick.Amount * part;
                line.TickAmount += tickEff;
                line.Ticks++;
                onTick?.Invoke(source, tickEff, buffs);
            }
        }
    }

    internal static long Unscramble(string field)
    {
        if (field.Length <= 4) return 0;

        var damage = ParseHex(field.AsSpan(0, field.Length - 4));

        if (field[^4] == '4')
        {
            var right = ParseHex(field.AsSpan(field.Length - 2));
            damage = damage - right + (right << 16);
        }

        return damage;
    }

    private static Dictionary<string, double> ComputeGcdUptime(
        Dictionary<string, List<(DateTime Start, DateTime Resolve, float CastSec, float RecastSec)>> gcdCasts,
        List<DateTime> partyEnemyHits,
        DateTime fightStart,
        DateTime fightEnd)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);

        DateTime? firstGcd = null;
        DateTime? lastGcdEnd = null;
        foreach (var casts in gcdCasts.Values)
        {
            foreach (var c in casts)
            {
                if (firstGcd is null || c.Start < firstGcd.Value) firstGcd = c.Start;
                var recastEnd = c.Start.AddSeconds(c.RecastSec);
                var end = c.Resolve > recastEnd ? c.Resolve : recastEnd;
                if (lastGcdEnd is null || end > lastGcdEnd.Value) lastGcdEnd = end;
            }
        }

        if (firstGcd is { } fg && fg > fightStart) fightStart = fg;
        if (lastGcdEnd is { } lg && lg < fightEnd) fightEnd = lg;

        var totalSec = (fightEnd - fightStart).TotalSeconds;
        if (totalSec <= 1.0) return result;

        var downtime = new List<(DateTime Start, DateTime End)>();
        var downSec = 0d;
        if (partyEnemyHits.Count > 1)
        {
            partyEnemyHits.Sort();
            for (var i = 1; i < partyEnemyHits.Count; i++)
            {
                var gap = (partyEnemyHits[i] - partyEnemyHits[i - 1]).TotalSeconds;
                if (gap > 5.0)
                {
                    var dStart = partyEnemyHits[i - 1].AddSeconds(2.5);
                    var dEnd = partyEnemyHits[i];
                    if (dEnd > dStart)
                    {
                        downtime.Add((dStart, dEnd));
                        downSec += (dEnd - dStart).TotalSeconds;
                    }
                }
            }
        }

        var targetableSec = Math.Max(1.0, totalSec - downSec);

        foreach (var (player, casts) in gcdCasts)
        {
            if (casts.Count == 0) continue;
            casts.Sort((a, b) => a.Start.CompareTo(b.Start));

            var samples = new List<double>();
            for (var i = 1; i < casts.Count; i++)
            {
                if (casts[i - 1].RecastSec < 2.4f || casts[i - 1].CastSec > 2.55f) continue;
                var dt = (casts[i].Start - casts[i - 1].Start).TotalSeconds;
                if (dt is >= 1.85 and <= 2.65) samples.Add(dt);
            }

            var baseGcd = 2.50;
            if (samples.Count >= 5)
            {
                samples.Sort();
                baseGcd = Math.Clamp(samples[samples.Count / 4], 1.90, 2.50);
            }
            var haste = baseGcd / 2.50;

            var spans = new List<(DateTime Start, DateTime End)>(casts.Count);
            foreach (var c in casts)
            {
                var recastDur = c.RecastSec >= 2.0f ? c.RecastSec * haste : c.RecastSec;
                var recastEnd = c.Start.AddSeconds(recastDur);
                var rawEnd = c.Resolve > recastEnd ? c.Resolve : recastEnd;

                var a = c.Start < fightStart ? fightStart : c.Start;
                var b = rawEnd > fightEnd ? fightEnd : rawEnd;
                if (b > a) spans.Add((a, b));
            }

            if (spans.Count == 0) continue;

            var activeSec = 0d;
            var curS = spans[0].Start;
            var curE = spans[0].End;

            void AddSpan(DateTime s0, DateTime e0)
            {
                var len = (e0 - s0).TotalSeconds;
                foreach (var (ds, de) in downtime)
                {
                    var ovS = s0 > ds ? s0 : ds;
                    var ovE = e0 < de ? e0 : de;
                    if (ovE > ovS) len -= (ovE - ovS).TotalSeconds;
                }
                if (len > 0) activeSec += len;
            }

            for (var i = 1; i < spans.Count; i++)
            {
                if (spans[i].Start <= curE)
                {
                    if (spans[i].End > curE) curE = spans[i].End;
                }
                else
                {
                    AddSpan(curS, curE);
                    curS = spans[i].Start;
                    curE = spans[i].End;
                }
            }
            AddSpan(curS, curE);

            result[player] = Math.Clamp(activeSec / targetableSec * 100.0, 0.0, 100.0);
        }

        return result;
    }

    private static void ClassifyDeaths(
        FightAbilities result,
        List<(DateTime At, string Player)> deaths,
        HashSet<string> deadAtEnd,
        int partyCount,
        DateTime? lastRez,
        DateTime fightStart,
        DateTime fightEnd)
    {
        if (deaths.Count == 0) return;

        deaths.Sort((a, b) => a.At.CompareTo(b.At));

        var isWipe = partyCount >= 4 && deadAtEnd.Count * 2 >= partyCount;
        result.IsWipe = isWipe;

        DateTime? wipeCutoff = null;
        if (isWipe)
        {
            var windowStart = fightEnd.AddSeconds(-30.0);
            if (lastRez is { } rez && rez > windowStart) windowStart = rez;

            foreach (var (at, _) in deaths)
            {
                if (at >= windowStart)
                {
                    wipeCutoff = at.AddSeconds(3.0);
                    break;
                }
            }
        }

        foreach (var (at, player) in deaths)
        {
            var wipeDeath = wipeCutoff is { } cut && at > cut;
            var cur = result.Deaths.GetValueOrDefault(player);
            result.Deaths[player] = wipeDeath ? (cur.Effective, cur.Wipe + 1) : (cur.Effective + 1, cur.Wipe);

            var offset = at > fightStart ? at - fightStart : TimeSpan.Zero;
            result.DeathOrder.Add((offset, player, wipeDeath));
        }
    }

    private static long ParseHex(ReadOnlySpan<char> s)
        => long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static long ParseLong(string s)
        => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static DateTime ParseTime(string s)
        => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.LocalDateTime : default;
}
