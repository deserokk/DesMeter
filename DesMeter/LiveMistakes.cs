using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Types;
using Lumina.Excel.Sheets;

namespace DesMeter;

internal static class LiveMistakes
{
    private static HashSet<uint>? damageDownIds;
    private static HashSet<uint>? vulnUpIds;

    private static DateTime nextScan = DateTime.MinValue;

    private static readonly Dictionary<string, (int DamageDowns, int Vulns)> Counts = new(StringComparer.Ordinal);
    private static readonly Dictionary<(uint EntityId, bool IsDd), (float Remaining, ushort Stacks, bool Active)> Active = new();
    private static readonly HashSet<(uint EntityId, bool IsDd)> SeenThisTick = new();

    private static void EnsureIds()
    {
        if (damageDownIds is not null) return;
        damageDownIds = new HashSet<uint>();
        vulnUpIds = new HashSet<uint>();

        var sheet = Plugin.Data.GetExcelSheet<Status>();
        if (sheet is null) return;

        foreach (var row in sheet)
        {
            var name = row.Name.ExtractText();
            if (name == "Damage Down") damageDownIds.Add(row.RowId);
            else if (name == "Vulnerability Up") vulnUpIds.Add(row.RowId);
        }
    }

    internal static void Reset()
    {
        Counts.Clear();
        Active.Clear();
        nextScan = DateTime.MinValue;
    }

    internal static (int DamageDowns, int Vulns) Get(string playerName)
        => Counts.TryGetValue(playerName, out var c) ? c : (0, 0);

    internal static void Tick(bool inCombat, bool pvp)
    {
        if (!inCombat || pvp) return;

        var now = DateTime.UtcNow;
        if (now < nextScan) return;
        nextScan = now.AddMilliseconds(500);

        EnsureIds();
        if (damageDownIds is null || vulnUpIds is null) return;

        SeenThisTick.Clear();

        var partyCount = Plugin.Party.Length;
        if (partyCount > 0)
        {
            for (var i = 0; i < partyCount; i++)
            {
                var member = Plugin.Party[i];
                if (member?.GameObject is IBattleChara bc)
                    ScanChara(bc, member.Name.TextValue);
            }
        }
        else if (Plugin.Objects.LocalPlayer is { } lp)
        {
            ScanChara(lp, lp.Name.TextValue);
        }

        if (Active.Count > 0)
        {
            List<(uint, bool)>? expired = null;
            foreach (var kv in Active)
            {
                if (!SeenThisTick.Contains(kv.Key))
                {
                    expired ??= new List<(uint, bool)>();
                    expired.Add(kv.Key);
                }
            }
            if (expired is not null)
                foreach (var k in expired) Active.Remove(k);
        }
    }

    private static void ScanChara(IBattleChara bc, string name)
    {
        if (string.IsNullOrEmpty(name)) return;

        var entityId = bc.EntityId;
        foreach (var st in bc.StatusList)
        {
            var isDd = damageDownIds!.Contains(st.StatusId);
            var isVuln = !isDd && vulnUpIds!.Contains(st.StatusId);
            if (!isDd && !isVuln) continue;

            var rem = st.RemainingTime;
            var stacks = st.Param;
            var key = (entityId, isDd);
            SeenThisTick.Add(key);

            if (!Active.TryGetValue(key, out var prev))
            {

                var minDur = isDd ? 13f : 25f;
                Active[key] = (rem, stacks, true);
                if (rem >= minDur) Increment(name, isDd);
            }
            else
            {

                var refreshed = isDd
                    ? (stacks > prev.Stacks || rem > prev.Remaining + 3.0f)
                    : (stacks > prev.Stacks || (stacks >= 16 && rem > prev.Remaining + 3.0f));
                if (refreshed) Increment(name, isDd);
                Active[key] = (rem, stacks, true);
            }
        }
    }

    private static void Increment(string name, bool isDd)
    {
        var cur = Counts.GetValueOrDefault(name);
        Counts[name] = isDd ? (cur.DamageDowns + 1, cur.Vulns) : (cur.DamageDowns, cur.Vulns + 1);
    }
}
