using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DesMeter;

internal readonly record struct LogFileInfo(
    string FullPath,
    string FileName,
    DateTime LastWriteTime,
    long SizeBytes,
    bool IsActive);

internal static class LogImporter
{
    private const double IdleSplitSeconds = 30.0;
    private const int MinDurationSeconds = 5;

    internal static List<LogFileInfo> ListLogs()
    {
        var result = new List<LogFileInfo>();
        try
        {
            var dir = LogAnchor.LogFolder();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return result;

            var files = new DirectoryInfo(dir)
                        .GetFiles("Network_*.log")
                        .OrderByDescending(f => f.CreationTimeUtc)
                        .ToList();

            for (var i = 0; i < files.Count; i++)
            {
                var f = files[i];
                var size = f.Length;
                if (i == 0)
                {
                    try
                    {
                        using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read,
                                                      FileShare.ReadWrite | FileShare.Delete);
                        size = fs.Length;
                    }
                    catch
                    {
                    }
                }
                result.Add(new LogFileInfo(f.FullName, f.Name, f.LastWriteTime, size, i == 0));
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"Could not list IINACT logs: {ex.Message}");
        }
        return result;
    }

    internal static (int Deleted, long BytesFreed) PruneOldLogs(int retentionDays)
    {
        if (retentionDays <= 0) return (0, 0);

        var deleted = 0;
        long freed = 0;
        var cutoff = DateTime.Now.AddDays(-retentionDays);
        var safetyCutoff = DateTime.Now.AddHours(-24);

        foreach (var log in ListLogs())
        {
            if (log.IsActive) continue;
            if (log.LastWriteTime > cutoff || log.LastWriteTime > safetyCutoff) continue;

            try
            {
                File.Delete(log.FullPath);
                deleted++;
                freed += log.SizeBytes;
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Could not prune old log {log.FileName}: {ex.Message}");
            }
        }

        try
        {
            var recDir = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "history", "recordings");
            if (Directory.Exists(recDir))
            {
                foreach (var rec in new DirectoryInfo(recDir).GetFiles("*.rec"))
                {
                    if (rec.LastWriteTime <= cutoff && rec.LastWriteTime <= safetyCutoff)
                    {
                        try { rec.Delete(); } catch { }
                    }
                }
            }
        }
        catch
        {
        }

        if (deleted > 0)
            Plugin.Log.Information($"Pruned {deleted} old IINACT log(s), freed {freed / (1024.0 * 1024.0):0.1} MB.");

        return (deleted, freed);
    }

    internal static Task<List<Snapshot>> ImportAsync(string logPath, string localName)
        => Task.Run(() => Import(logPath, localName));

    private sealed class ActorStats
    {
        public string Name = string.Empty;
        public string Job = string.Empty;
        public double Damage;
        public double Healed;
        public double DamageTaken;
        public int Deaths;
    }

    private sealed class PendingFight
    {
        public string Title = string.Empty;
        public string Zone = string.Empty;
        public DateTime StartedAt;
        public DateTime LastEventAt;
        public long LogOffset;
        public Dictionary<string, ActorStats> Actors = new(StringComparer.Ordinal);
        public Dictionary<string, double> EnemyDamageTaken = new(StringComparer.Ordinal);
        public Dictionary<string, (string Name, long MinHp, long MaxHp, bool Dead)> EnemyHpById = new(StringComparer.OrdinalIgnoreCase);
        public bool Victory;
    }

    private static List<Snapshot> Import(string logPath, string localName)
    {
        var snapshots = new List<Snapshot>();
        if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath)) return snapshots;

        var jobAbbrevs = new Dictionary<uint, string>();
        foreach (var cj in Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>())
        {
            var abbr = cj.Abbreviation.ExtractText();
            if (!string.IsNullOrEmpty(abbr))
                jobAbbrevs[cj.RowId] = abbr.ToUpperInvariant();
        }

        var recordings = new List<(DateTime At, string Path)>();
        try
        {
            var recDir = Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "history", "recordings");
            if (Directory.Exists(recDir))
            {
                foreach (var rec in new DirectoryInfo(recDir).GetFiles("*.rec"))
                {
                    var stem = Path.GetFileNameWithoutExtension(rec.Name);
                    if (DateTime.TryParseExact(stem, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                                               DateTimeStyles.None, out var recAt))
                        recordings.Add((recAt, rec.FullName));
                }
            }
        }
        catch
        {
        }

        string FindSidecar(DateTime startedAt)
        {
            string best = string.Empty;
            double bestDiff = 15.0;
            foreach (var (at, path) in recordings)
            {
                var diff = Math.Abs((at - startedAt).TotalSeconds);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = path;
                }
            }
            return best;
        }

        var players = new Dictionary<string, (string Name, string Job)>(StringComparer.OrdinalIgnoreCase);
        var petOwner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var zone = string.Empty;
        PendingFight? current = null;

        void FinalizeCurrent()
        {
            if (current is null) return;
            var fight = current;
            current = null;

            var secs = (int)Math.Round((fight.LastEventAt - fight.StartedAt).TotalSeconds);
            if (secs < MinDurationSeconds || fight.Actors.Count == 0) return;

            var totalDmg = fight.Actors.Values.Sum(a => a.Damage);
            var totalHeal = fight.Actors.Values.Sum(a => a.Healed);
            if (totalDmg <= 0) return;

            var title = fight.Title;
            if (fight.EnemyDamageTaken.Count > 0)
            {
                var topEnemy = fight.EnemyDamageTaken.OrderByDescending(kv => kv.Value).First().Key;
                if (!string.IsNullOrWhiteSpace(topEnemy)) title = topEnemy;
            }
            if (string.IsNullOrWhiteSpace(title)) title = string.IsNullOrEmpty(fight.Zone) ? "Encounter" : fight.Zone;

            var rows = fight.Actors.Values
                .Where(a => a.Damage > 0 || a.Healed > 0 || a.DamageTaken > 0 || a.Deaths > 0)
                .Select(a =>
                {
                    var isSelf = localName.Length > 0 && a.Name.Equals(localName, StringComparison.OrdinalIgnoreCase);
                    return new MeterRow(
                        a.Name,
                        a.Job,
                        a.Damage / secs,
                        a.Damage,
                        totalDmg > 0 ? a.Damage / totalDmg * 100d : 0d,
                        a.Healed / secs,
                        a.Healed,
                        totalHeal > 0 ? a.Healed / totalHeal * 100d : 0d,
                        a.Deaths,
                        isSelf)
                    {
                        DamageTaken = a.DamageTaken,
                    };
                })
                .OrderByDescending(r => r.Damage)
                .ToList();

            if (rows.Count == 0) return;

            var bossHpPct = -1f;
            var killed = fight.Victory;
            (string Name, long MinHp, long MaxHp, bool Dead)? mainBoss = null;
            foreach (var entry in fight.EnemyHpById.Values)
            {
                if (!entry.Name.Equals(title, StringComparison.OrdinalIgnoreCase) || entry.MaxHp <= 0) continue;
                if (mainBoss is null || entry.MaxHp > mainBoss.Value.MaxHp)
                    mainBoss = entry;
            }
            if (mainBoss is { } bhp)
            {
                if (bhp.Dead || bhp.MinHp <= 0)
                {
                    killed = true;
                    bossHpPct = 0f;
                }
                else
                {
                    bossHpPct = Math.Clamp((float)(bhp.MinHp * 100.0 / bhp.MaxHp), 0.1f, 100f);
                }
            }
            if (killed) bossHpPct = 0f;

            var span = TimeSpan.FromSeconds(secs);
            snapshots.Add(new Snapshot
            {
                Title = title,
                Zone = fight.Zone,
                Duration = $"{(int)span.TotalMinutes:00}:{span.Seconds:00}",
                DurationSeconds = secs,
                StartedAt = fight.StartedAt,
                CapturedAt = fight.LastEventAt,
                LogFile = logPath,
                LogOffset = fight.LogOffset,
                RecordingFile = FindSidecar(fight.StartedAt),
                TotalDamage = totalDmg,
                RaidDps = totalDmg / secs,
                RaidHps = totalHeal / secs,
                MaxDamage = rows.Max(r => r.Damage),
                MaxHealed = rows.Max(r => r.Healed),
                Rows = rows,
                Imported = true,
                BossHpPct = bossHpPct,
                Killed = killed,
            });
        }

        string? ResolvePlayer(string entityId, string rawName)
        {
            if (entityId.StartsWith("10", StringComparison.OrdinalIgnoreCase))
                return players.TryGetValue(entityId, out var info) ? info.Name : rawName;
            if (petOwner.TryGetValue(entityId, out var ownerId) && players.TryGetValue(ownerId, out var oInfo))
                return oInfo.Name;
            return null;
        }

        string ResolveJob(string entityId, string playerName)
        {
            if (players.TryGetValue(entityId, out var info) && info.Job.Length > 0) return info.Job;
            if (petOwner.TryGetValue(entityId, out var ownerId) && players.TryGetValue(ownerId, out var oInfo)) return oInfo.Job;
            foreach (var p in players.Values)
                if (p.Name.Equals(playerName, StringComparison.OrdinalIgnoreCase) && p.Job.Length > 0)
                    return p.Job;
            return string.Empty;
        }

        ActorStats GetActor(PendingFight fight, string entityId, string playerName)
        {
            if (!fight.Actors.TryGetValue(playerName, out var a))
            {
                fight.Actors[playerName] = a = new ActorStats
                {
                    Name = playerName,
                    Job = ResolveJob(entityId, playerName),
                };
            }
            else if (a.Job.Length == 0)
            {
                a.Job = ResolveJob(entityId, playerName);
            }
            return a;
        }

        using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read,
                                      FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536);

        long bytePos = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var lineOffset = bytePos;
            bytePos += Encoding.UTF8.GetByteCount(line) + 1;

            if (line.Length < 4 || line[2] != '|') continue;
            var code = line.AsSpan(0, 2);

            if (code.SequenceEqual("01"))
            {
                FinalizeCurrent();
                var f = line.Split('|');
                if (f.Length >= 4) zone = f[3];
                players.Clear();
                petOwner.Clear();
                continue;
            }

            if (code.SequenceEqual("03"))
            {
                var f = line.Split('|');
                if (f.Length < 7) continue;
                var id = f[2];
                var name = f[3];
                if (id.StartsWith("10", StringComparison.OrdinalIgnoreCase))
                {
                    var job = uint.TryParse(f[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var jid)
                           && jobAbbrevs.TryGetValue(jid, out var abbr)
                        ? abbr
                        : string.Empty;
                    players[id] = (name, job);
                }
                else if (f[6].StartsWith("10", StringComparison.OrdinalIgnoreCase))
                {
                    petOwner[id] = f[6];
                }
                continue;
            }

            if (code.SequenceEqual("33"))
            {
                var f = line.Split('|');

                if (f.Length >= 4 && f[3] is "40000005" or "40000010" or "40000003")
                {
                    if (f[3] == "40000003" && current is not null) current.Victory = true;
                    FinalizeCurrent();
                }
                continue;
            }

            if (!code.SequenceEqual("21") && !code.SequenceEqual("22") && !code.SequenceEqual("24") && !code.SequenceEqual("25"))
                continue;

            var parts = line.Split('|');
            if (parts.Length < 6) continue;
            if (!DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
                continue;
            var ts = dto.LocalDateTime;

            if (current is not null && (ts - current.LastEventAt).TotalSeconds > IdleSplitSeconds)
                FinalizeCurrent();

            if (code.SequenceEqual("25"))
            {

                if (current is not null)
                {
                    if (parts[2].StartsWith("10", StringComparison.OrdinalIgnoreCase))
                    {
                        var pName = ResolvePlayer(parts[2], parts[3]);
                        if (!string.IsNullOrEmpty(pName))
                        {
                            GetActor(current, parts[2], pName).Deaths++;
                            current.LastEventAt = ts;
                        }
                    }
                    else if (parts[2].StartsWith("4", StringComparison.OrdinalIgnoreCase) && !petOwner.ContainsKey(parts[2]))
                    {
                        var eId = parts[2];
                        var eName = parts[3];
                        if (current.EnemyHpById.TryGetValue(eId, out var prevHp))
                            current.EnemyHpById[eId] = (prevHp.Name, 0, prevHp.MaxHp, true);
                        else
                            current.EnemyHpById[eId] = (eName, 0, 1, true);
                    }
                }
                continue;
            }

            if (code.SequenceEqual("24"))
            {

                if (parts.Length < 9) continue;
                var isDot = parts[4].Equals("DoT", StringComparison.OrdinalIgnoreCase);
                var isHot = parts[4].Equals("HoT", StringComparison.OrdinalIgnoreCase);
                if (!isDot && !isHot) continue;
                if (!long.TryParse(parts[6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var amt) || amt <= 0)
                    continue;

                var srcId = parts[7];
                var tgtId = parts[2];

                if (isDot && tgtId.StartsWith("4", StringComparison.OrdinalIgnoreCase) && !petOwner.ContainsKey(tgtId))
                {
                    var srcPlayer = ResolvePlayer(srcId, parts[8]);
                    if (!string.IsNullOrEmpty(srcPlayer))
                    {
                        current ??= new PendingFight { Zone = zone, Title = parts[3], StartedAt = ts, LastEventAt = ts, LogOffset = Math.Max(0, lineOffset - 4096) };
                        GetActor(current, srcId, srcPlayer).Damage += amt;
                        current.EnemyDamageTaken[parts[3]] = current.EnemyDamageTaken.GetValueOrDefault(parts[3]) + amt;
                        current.LastEventAt = ts;
                    }
                }
                else if (isHot && current is not null && tgtId.StartsWith("10", StringComparison.OrdinalIgnoreCase))
                {
                    var srcPlayer = ResolvePlayer(srcId, parts[8]);
                    if (!string.IsNullOrEmpty(srcPlayer))
                    {
                        GetActor(current, srcId, srcPlayer).Healed += amt;
                        current.LastEventAt = ts;
                    }
                }
                continue;
            }

            if (parts.Length < 10) continue;
            var sId = parts[2];
            var tId = parts[6];
            var srcIsPlayer = ResolvePlayer(sId, parts[3]);
            var tgtIsPlayer = ResolvePlayer(tId, parts[7]);
            var tgtIsEnemy = tId.StartsWith("4", StringComparison.OrdinalIgnoreCase) && !petOwner.ContainsKey(tId);

            if (current is not null && tgtIsEnemy && parts.Length >= 26
                && long.TryParse(parts[24], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tgtCurHp)
                && long.TryParse(parts[25], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tgtMaxHp)
                && tgtMaxHp > 0)
            {
                var eName = parts[7];
                if (current.EnemyHpById.TryGetValue(tId, out var prevHp))
                    current.EnemyHpById[tId] = (prevHp.Name, Math.Min(prevHp.MinHp, tgtCurHp), Math.Max(prevHp.MaxHp, tgtMaxHp), prevHp.Dead || tgtCurHp <= 0);
                else
                    current.EnemyHpById[tId] = (eName, tgtCurHp, tgtMaxHp, tgtCurHp <= 0);
            }

            for (var slot = 0; slot < 8; slot++)
            {
                var fi = 8 + slot * 2;
                if (fi + 1 >= parts.Length) break;
                var flagStr = parts[fi];
                var valStr = parts[fi + 1];
                if (string.IsNullOrEmpty(flagStr) || flagStr == "0") continue;

                if (!uint.TryParse(flagStr, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags)) continue;
                var effectType = flags & 0xFFu;
                var amount = DecodeAmount(valStr);
                if (amount <= 0) continue;

                if (effectType is 3 or 5 or 6)
                {
                    if (!string.IsNullOrEmpty(srcIsPlayer) && tgtIsEnemy)
                    {
                        current ??= new PendingFight
                        {
                            Zone = zone,
                            Title = parts[7],
                            StartedAt = ts,
                            LastEventAt = ts,
                            LogOffset = Math.Max(0, lineOffset - 4096),
                        };
                        GetActor(current, sId, srcIsPlayer).Damage += amount;
                        current.EnemyDamageTaken[parts[7]] = current.EnemyDamageTaken.GetValueOrDefault(parts[7]) + amount;
                        current.LastEventAt = ts;
                    }
                    else if (current is not null && !string.IsNullOrEmpty(tgtIsPlayer) && sId.StartsWith("4", StringComparison.OrdinalIgnoreCase))
                    {
                        GetActor(current, tId, tgtIsPlayer).DamageTaken += amount;
                        current.LastEventAt = ts;
                    }
                }
                else if (effectType == 4 && current is not null && !string.IsNullOrEmpty(srcIsPlayer) && !string.IsNullOrEmpty(tgtIsPlayer))
                {
                    GetActor(current, sId, srcIsPlayer).Healed += amount;
                    current.LastEventAt = ts;
                }
            }
        }

        FinalizeCurrent();
        return snapshots;
    }

    private static long DecodeAmount(string field)
    {
        if (string.IsNullOrEmpty(field) || field == "0") return 0;
        var padded = field.Length >= 8 ? field : field.PadLeft(8, '0');
        var hi = uint.TryParse(padded.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : 0u;
        var lo = uint.TryParse(padded.AsSpan(4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var l) ? l : 0u;
        var shift = (lo & 0xFF00u) == 0x4000u;
        if (!shift) return hi;
        var extra = lo & 0xFFu;
        return hi - extra + (extra << 16);
    }
}
