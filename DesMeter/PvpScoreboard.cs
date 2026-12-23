using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DesMeter;

internal sealed record PvpScoreboardRow(
    string Name,
    string World,
    string Job,
    int Team,
    string Alliance,
    int Kills,
    int Deaths,
    int Assists,
    long DamageDealt,
    long DamageTaken,
    long HpRestored,
    int ObjectiveValue,
    string ObjectiveText,
    bool IsSelf);

internal sealed class PvpScoreboard
{
    public string Mode = string.Empty;
    public int TeamMode;
    public string Banner = string.Empty;
    public string Duration = string.Empty;
    public int DurationSeconds;
    public string Zone = string.Empty;
    public DateTime CapturedAt = DateTime.Now;
    public List<PvpScoreboardRow> Rows = new();
}

internal sealed class PvpScoreboardWatcher : IDisposable
{
    private const string FrontlineAddon = "FrontlineRecord";
    private const string CrystallineAddon = "MKSRecord";

    private readonly Func<string> localName;
    private readonly Action<PvpScoreboard> onCaptured;
    private readonly Dictionary<uint, string> jobAbbrevs = new();

    private string lastSignature = string.Empty;
    private DateTime lastCaptureUtc = DateTime.MinValue;

    internal PvpScoreboardWatcher(Func<string> localName, Action<PvpScoreboard> onCaptured)
    {
        this.localName = localName;
        this.onCaptured = onCaptured;

        foreach (var cj in Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>())
        {
            var abbr = cj.Abbreviation.ExtractText();
            if (!string.IsNullOrEmpty(abbr))
                this.jobAbbrevs[cj.RowId] = abbr.ToUpperInvariant();
        }

        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, FrontlineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, FrontlineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, CrystallineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, CrystallineAddon, this.OnAddonEvent);
    }

    private unsafe void OnAddonEvent(AddonEvent type, AddonArgs args)
    {
        try
        {
            var unit = (AtkUnitBase*)args.Addon.Address;
            if (unit == null || unit->AtkValues == null || unit->AtkValuesCount < 24) return;

            var isFrontline = string.Equals(args.AddonName, FrontlineAddon, StringComparison.Ordinal);
            var count = (int)ReadUInt(unit->AtkValues, 23);
            if (count <= 0 || count > 72) return;
            if (24 + count * 20 > unit->AtkValuesCount) return;

            var banner = ReadString(unit->AtkValues, 3);
            var duration = ReadString(unit->AtkValues, 22);
            var durationSec = ParseDuration(duration);
            var me = this.localName();

            var rows = new List<PvpScoreboardRow>(count);
            long totalDmg = 0;

            for (var i = 0; i < count; i++)
            {
                var b = 24 + i * 20;
                var rawName = ReadString(unit->AtkValues, b + 1);
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                var (cleanName, alliance) = SplitAlliancePrefix(rawName);
                var team = (int)ReadUInt(unit->AtkValues, b + 0);
                var iconId = ReadUInt(unit->AtkValues, b + 2);
                var jobId = iconId is >= 62100 and < 62200 ? iconId - 62100 : 0;
                var job = this.jobAbbrevs.TryGetValue(jobId, out var abbr) ? abbr : string.Empty;
                var world = ReadString(unit->AtkValues, b + 3);
                var kills = (int)ReadUInt(unit->AtkValues, b + 4);
                var deaths = (int)ReadUInt(unit->AtkValues, b + 5);
                var dmgDealt = (long)ReadUInt(unit->AtkValues, b + 7);
                var dmgTaken = (long)ReadUInt(unit->AtkValues, b + 8);
                var hpRestored = (long)ReadUInt(unit->AtkValues, b + 9);
                var objText = isFrontline ? string.Empty : ReadString(unit->AtkValues, b + 11);
                var objVal = isFrontline ? ReadInt(unit->AtkValues, b + 15) : 0;
                var assists = (int)ReadUInt(unit->AtkValues, b + 16);
                var isSelf = me.Length > 0 && cleanName.Equals(me, StringComparison.OrdinalIgnoreCase);

                totalDmg += dmgDealt;
                rows.Add(new PvpScoreboardRow(
                    cleanName, world, job, team, alliance,
                    kills, deaths, assists,
                    dmgDealt, dmgTaken, hpRestored,
                    objVal, objText, isSelf));
            }

            if (rows.Count == 0) return;

            var sig = $"{args.AddonName}|{duration}|{banner}|{rows.Count}|{totalDmg}";
            var nowUtc = DateTime.UtcNow;
            if (sig == this.lastSignature && (nowUtc - this.lastCaptureUtc).TotalMinutes < 3)
                return;

            this.lastSignature = sig;
            this.lastCaptureUtc = nowUtc;

            var zone = Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
                             .GetRowOrDefault(Plugin.ClientState.TerritoryType)?
                             .PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty;

            var board = new PvpScoreboard
            {
                Mode = isFrontline ? "Frontline" : "Crystalline Conflict",
                TeamMode = isFrontline ? 18 : 28,
                Banner = banner,
                Duration = duration,
                DurationSeconds = Math.Max(1, durationSec),
                Zone = zone,
                CapturedAt = DateTime.Now,
                Rows = rows.OrderByDescending(r => r.DamageDealt).ToList(),
            };

            Probe.Line($"pvp scoreboard captured ({board.Mode}): {board.Rows.Count} players, "
                     + $"duration={board.Duration}, totalDmg={totalDmg:N0}, banner=\"{board.Banner}\"");
            this.onCaptured(board);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Failed to read PvP scoreboard ({args.AddonName}): {ex.Message}");
        }
    }

    private static unsafe uint ReadUInt(AtkValue* vals, int index)
    {
        var v = vals[index];
        return v.Type.ToString() switch
        {
            "UInt" => v.UInt,
            "Int" => v.Int > 0 ? (uint)v.Int : 0,
            _ => 0,
        };
    }

    private static unsafe int ReadInt(AtkValue* vals, int index)
    {
        var v = vals[index];
        return v.Type.ToString() switch
        {
            "Int" => v.Int,
            "UInt" => (int)v.UInt,
            _ => 0,
        };
    }

    private static unsafe string ReadString(AtkValue* vals, int index)
    {
        var v = vals[index];
        var t = v.Type.ToString();
        if (t is "String" or "String8" or "ManagedString")
            return v.GetValueAsString() ?? string.Empty;
        return string.Empty;
    }

    private static (string Name, string Alliance) SplitAlliancePrefix(string raw)
    {
        var alliance = string.Empty;
        var start = 0;

        while (start < raw.Length && raw[start] is >= '\uE000' and <= '\uF8FF')
        {
            alliance = raw[start] switch
            {
                '\uE071' => "A",
                '\uE072' => "B",
                '\uE073' => "C",
                _ => alliance,
            };
            start++;
        }

        return (raw[start..].Trim(), alliance);
    }

    private static int ParseDuration(string duration)
    {
        if (string.IsNullOrWhiteSpace(duration)) return 0;
        var parts = duration.Split(':');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var m)
            && int.TryParse(parts[1], out var s))
            return m * 60 + s;
        if (parts.Length == 3
            && int.TryParse(parts[0], out var h)
            && int.TryParse(parts[1], out var m2)
            && int.TryParse(parts[2], out var s2))
            return h * 3600 + m2 * 60 + s2;
        return 0;
    }

    public void Dispose()
    {
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, FrontlineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostRefresh, FrontlineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, CrystallineAddon, this.OnAddonEvent);
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PostRefresh, CrystallineAddon, this.OnAddonEvent);
    }
}
