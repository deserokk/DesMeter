using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json.Linq;

namespace DesMeter;

internal sealed record MeterRow(
    string Name, string Job,
    double Dps, double Damage, double DamagePct,
    double Hps, double Healed, double HealedPct,
    int Deaths, bool IsSelf)
{

    public double CritPct { get; init; }

    public double DirectHitPct { get; init; }

    public double OverHealPct { get; init; }

    public double DamageTaken { get; init; }

    public double HealsTaken { get; init; }

    public string MaxHit { get; init; } = string.Empty;

    public int Team { get; init; } = -1;

    public double RdpsDamage { get; init; }

    public double Rdps { get; init; }

    public int DamageDowns { get; init; }

    public int Vulns { get; init; }
}

internal sealed class Snapshot
{
    public string Title = string.Empty;
    public string Zone = string.Empty;

    public int TeamMode;

    public bool Pvp;
    public string Duration = string.Empty;

    public int DurationSeconds;

    public DateTime CapturedAt = DateTime.Now;

    public DateTime StartedAt = DateTime.Now;

    public string LogFile = string.Empty;

    public string RecordingFile = string.Empty;

    public long LogOffset;
    public double RaidDps;
    public double RaidHps;
    public double MaxDamage;
    public double MaxHealed;

    public double TotalDamage;

    public List<MeterRow> Rows = new();

    public PvpScoreboard? Scoreboard;

    public bool Imported;

    public float BossHpPct = -1f;

    public bool Killed;

    [Newtonsoft.Json.JsonIgnore]
    internal volatile List<MeterRow>? RdpsRows;

    [Newtonsoft.Json.JsonIgnore]
    internal volatile bool RdpsReady;

    [Newtonsoft.Json.JsonIgnore]
    internal volatile bool RdpsQueued;
}

internal sealed class IinactLink : IDisposable
{

    internal const string RepoUrl = "https://raw.githubusercontent.com/marzent/IINACT/main/repo.json";

    private const string Channel = "DesMeter";

    private readonly ICallGateProvider<JObject, bool> receiver;
    private ICallGateSubscriber<JObject, bool>? sender;

    internal volatile Snapshot? Current;

    internal bool Stalled { get; set; }
    internal bool IinactInstalled { get; private set; }

    internal volatile float Cadence = 1f;

    private DateTime lastPayload = DateTime.MinValue;

    internal bool Connected { get; private set; }
    internal string? Trouble { get; private set; }

    internal volatile string LocalName = string.Empty;

    internal volatile string FirstTarget = string.Empty;

    private Snapshot? lastRaw;

    private bool checkedResume;

    private DateTime? encounterStart;
    private string anchorFile = string.Empty;
    private long anchorOffset;

    private bool muted;

    private bool holdPvpCurrent;

    private bool dumpedProbe;
    private DateTime nextAttempt = DateTime.MinValue;

    internal readonly History History = new();

    internal IinactLink()
    {

        this.receiver = Plugin.PluginInterface.GetIpcProvider<JObject, bool>(Channel);
        this.receiver.RegisterFunc(this.Receive);
    }

    internal void TryConnect()
    {
        if (this.Connected || DateTime.UtcNow < this.nextAttempt) return;
        this.nextAttempt = DateTime.UtcNow.AddSeconds(3);

        try
        {

            var ipcVersion = Plugin.PluginInterface
                                   .GetIpcSubscriber<Version>("IINACT.IpcVersion").InvokeFunc();

            if (ipcVersion.Major != 2)
            {
                this.Trouble = $"IINACT speaks IPC {ipcVersion}, this was built for 2.x.";
                return;
            }

            var created = Plugin.PluginInterface
                                .GetIpcSubscriber<string, bool>("IINACT.CreateSubscriber")
                                .InvokeFunc(Channel);

            if (!created)
            {

                this.Trouble = "IINACT refused the subscription. Reload it, then reload this.";
                return;
            }

            this.sender = Plugin.PluginInterface
                                .GetIpcSubscriber<JObject, bool>($"IINACT.IpcProvider.{Channel}");

            this.sender.InvokeAction(new JObject
            {
                ["call"] = "subscribe",
                ["events"] = new JArray("CombatData"),
            });

            this.Connected = true;
            this.Trouble = null;
            Plugin.Log.Information($"Attached to IINACT, IPC {ipcVersion}.");
            Probe.Line($"attached, IPC {ipcVersion}, subscribed CombatData + LogLine");
        }
        catch (Exception ex)
        {

            this.IinactInstalled = Plugin.PluginInterface.InstalledPlugins
                .Any(p => p.InternalName.Equals("IINACT", StringComparison.OrdinalIgnoreCase));
            this.Trouble = this.IinactInstalled
                ? "IINACT is installed but not loaded (waiting for patch update or disabled)."
                : "IINACT is not installed.";
            Plugin.Log.Debug($"IINACT not reachable yet: {ex.Message}");
        }
    }

    private bool Receive(JObject data)
    {
        try
        {
            if (data["type"]?.ToString() != "CombatData") return true;

            this.DumpProbeOnce(data);

            var snapshot = Build(data, this.LocalName, this.FirstTarget);

            var fresh = this.lastRaw is { } before && History.Ended(before, snapshot);
            this.lastRaw = snapshot;

            if (fresh)
            {
                this.FirstTarget = string.Empty;
                this.encounterStart = null;
                this.holdPvpCurrent = false;
                snapshot.Title = Name((data["Encounter"] as JObject)?["title"]?.ToString(), string.Empty);
            }
            else if (this.holdPvpCurrent)
            {

                return true;
            }

            if (!this.History.Pvp && this.History.StalePvpSkirmish(snapshot) is { } lastPvp)
            {
                this.Current = lastPvp;
                this.holdPvpCurrent = true;
                return true;
            }

            if (!this.checkedResume)
            {
                this.checkedResume = true;

                if (this.History.Continued(snapshot) is { } filed)
                {
                    this.encounterStart = filed.StartedAt;
                    (this.anchorFile, this.anchorOffset) = (filed.LogFile, filed.LogOffset);
                }
            }

            if (this.encounterStart is null && snapshot.TotalDamage > 0)
            {
                this.encounterStart = DateTime.Now;
                (this.anchorFile, this.anchorOffset) = LogAnchor.Current();
            }

            var arrived = DateTime.UtcNow;

            if (this.lastPayload != DateTime.MinValue)
            {

                var gap = (float)(arrived - this.lastPayload).TotalSeconds;
                if (gap is > 0.2f and < 5f) this.Cadence = (this.Cadence * 0.7f) + (gap * 0.3f);
            }

            this.lastPayload = arrived;

            snapshot.StartedAt = this.encounterStart ?? snapshot.CapturedAt;
            snapshot.LogFile = this.anchorFile;
            snapshot.LogOffset = this.anchorOffset;

            if (this.muted)
            {
                if (!fresh) return true;

                this.muted = false;
            }

            var shown = this.History.Observe(snapshot);

            if (HasAnything(shown) || this.Current is null)
            {

                if (this.Current is { } prev
                    && (prev.RdpsReady || prev.RdpsQueued)
                    && prev.StartedAt == shown.StartedAt
                    && prev.Rows.Count == shown.Rows.Count
                    && Math.Abs(prev.TotalDamage - shown.TotalDamage) < 0.5
                    && string.Equals(prev.Title, shown.Title, StringComparison.Ordinal))
                {
                    return true;
                }

                this.Current = shown;
            }
        }
        catch (Exception ex)
        {

            Plugin.Log.Error($"Bad CombatData: {ex.Message}");
        }

        return true;
    }

    internal void Watch(bool inCombat, DateTime lastEnemyHit)
    {
        var now = DateTime.UtcNow;
        var total = this.Current?.TotalDamage ?? 0;

        if (Math.Abs(total - this.lastAdvanceTotal) > 0.5)
        {
            this.lastAdvanceTotal = total;
            this.lastAdvance = now;
        }

        if (!inCombat)
        {
            this.damageSince = null;
            this.Stalled = false;
            return;
        }

        if (now - lastEnemyHit > Recent)
            this.damageSince = null;
        else
            this.damageSince ??= lastEnemyHit;

        this.Stalled = this.damageSince is { } since
                    && now - since > Patience
                    && now - this.lastAdvance > Patience;
    }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Recent = TimeSpan.FromSeconds(4);

    private DateTime? damageSince;
    private DateTime lastAdvance = DateTime.UtcNow;
    private double lastAdvanceTotal;

    private static bool HasAnything(Snapshot s)
    {
        if (s.TotalDamage > 0) return true;

        foreach (var r in s.Rows)
            if (r.Healed > 0 || r.DamageTaken > 0) return true;

        return false;
    }

    internal void HoldPvpSnapshot(Snapshot pvpSnap)
    {
        this.Current = pvpSnap;
        this.holdPvpCurrent = true;
    }

    internal void ReleasePvpHold()
    {
        this.holdPvpCurrent = false;
    }

    internal void MuteCurrent()
    {

        this.muted = this.Current is { TotalDamage: > 0 };
        this.holdPvpCurrent = false;
        this.Current = null;
    }

    private void DumpProbeOnce(JObject data)
    {
        if (this.dumpedProbe) return;
        this.dumpedProbe = true;

        try
        {
            var dir = Plugin.PluginInterface.ConfigDirectory;
            dir.Create();
            File.WriteAllText(Path.Combine(dir.FullName, "first-combatdata.json"), data.ToString());
            Plugin.Log.Information($"Wrote first CombatData to {dir.FullName}");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not write the probe file: {ex.Message}");
        }
    }

    internal static bool IsNpc(MeterRow r)
    {
        if (!string.IsNullOrEmpty(r.Job)) return false;
        if (r.IsSelf) return false;
        if (r.Name.Equals("Limit Break", StringComparison.OrdinalIgnoreCase)) return false;
        var open = r.Name.LastIndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && r.Name.EndsWith(')')) return false;
        return true;
    }

    private static Snapshot Build(JObject data, string localName, string firstTarget)
    {
        var encounter = data["Encounter"] as JObject;
        var combatants = data["Combatant"] as JObject;

        var rows = new List<MeterRow>();
        var droppedNpc = false;

        if (combatants != null)
        {
            foreach (var (name, token) in combatants)
            {
                if (token is not JObject c) continue;

                var isSelf = name.Equals("YOU", StringComparison.OrdinalIgnoreCase)
                          || (localName.Length > 0 && name.Equals(localName, StringComparison.OrdinalIgnoreCase));

                var row = new MeterRow(
                    name,
                    c["Job"]?.ToString().ToUpperInvariant() ?? string.Empty,
                    Num(c, "encdps"),
                    Num(c, "damage"),
                    Num(c, "damage%"),

                    Num(c, "enchps"),
                    Num(c, "healed"),
                    Num(c, "healed%"),
                    (int)Num(c, "deaths"),
                    isSelf)
                {
                    CritPct = Num(c, "crithit%"),
                    DirectHitPct = Num(c, "DirectHitPct"),
                    OverHealPct = Num(c, "OverHealPct"),
                    DamageTaken = Num(c, "damagetaken"),
                    HealsTaken = Num(c, "healstaken"),
                    MaxHit = c["maxhit"]?.ToString() ?? string.Empty,
                };

                if (IsNpc(row))
                {
                    droppedNpc = true;
                    continue;
                }

                rows.Add(row);
            }
        }

        var durationSec = encounter != null ? (int)Num(encounter, "DURATION") : 0;
        var totalDamage = encounter != null ? Num(encounter, "damage") : 0;
        var raidDps = encounter != null ? Num(encounter, "encdps") : 0;
        var raidHps = encounter != null ? Num(encounter, "enchps") : 0;

        if (droppedNpc)
        {
            var secs = Math.Max(1, durationSec);
            totalDamage = rows.Sum(r => r.Damage);
            var totalHealed = rows.Sum(r => r.Healed);
            raidDps = totalDamage / secs;
            raidHps = totalHealed / secs;
            rows = rows.Select(r => r with
            {
                DamagePct = totalDamage > 0 ? r.Damage / totalDamage * 100d : 0d,
                HealedPct = totalHealed > 0 ? r.Healed / totalHealed * 100d : 0d,
            }).ToList();
        }

        if (raidDps <= 0 && totalDamage > 0 && durationSec > 0)
            raidDps = totalDamage / durationSec;

        return new Snapshot
        {
            Title = Name(encounter?["title"]?.ToString(), firstTarget),
            Zone = encounter?["CurrentZoneName"]?.ToString() ?? string.Empty,
            Duration = encounter?["duration"]?.ToString() ?? string.Empty,
            DurationSeconds = durationSec,
            RaidDps = raidDps,
            TotalDamage = totalDamage,
            MaxDamage = rows.Count > 0 ? rows.Max(r => r.Damage) : 0,
            MaxHealed = rows.Count > 0 ? rows.Max(r => r.Healed) : 0,
            RaidHps = raidHps,
            Rows = rows,
        };
    }

    private static string Name(string? title, string firstTarget)
        => string.IsNullOrEmpty(title) || title == "Encounter"
            ? firstTarget
            : title;

    private static double Num(JObject o, string key)
    {
        var s = o[key]?.ToString();
        if (string.IsNullOrEmpty(s)) return 0;

        s = s.Replace(",", string.Empty).Replace("%", string.Empty).Trim();
        if (!double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)) return 0;

        return double.IsFinite(v) ? v : 0;
    }

    public void Dispose()
    {
        try
        {
            if (this.Connected)
                Plugin.PluginInterface.GetIpcSubscriber<string, bool>("IINACT.Unsubscribe")
                      .InvokeFunc(Channel);
        }
        catch (Exception ex)
        {

            Plugin.Log.Debug($"Unsubscribe went nowhere: {ex.Message}");
        }

        this.receiver.UnregisterFunc();
    }
}
