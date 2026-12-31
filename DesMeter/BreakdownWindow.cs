using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using DesMeter.UI;

namespace DesMeter;

internal sealed class BreakdownWindow : Window, IDisposable
{
    private readonly Configuration config;
    private readonly History history;
    private readonly Func<string> localName;
    private readonly Chrome.WindowScaler scaler = new(new Vector2(760, 500), new Vector2(980, 660), new Vector2(1600, 1100));

    private Snapshot? snapshot;
    private string who = string.Empty;
    private bool minimized;
    private bool showHistory;
    private bool showCompare;
    private bool damageByTarget;
    private bool showDeathRecap;
    private bool showMistakes;
    private Snapshot? compareSnapB;
    private string compareWhoB = string.Empty;
    private Task<FightAbilities>? compareAbilitiesB;
    private Snapshot? compareAbilitiesBFor;
    private CancellationTokenSource? compareCancel;
    private int historyFilter;
    private List<LogFileInfo>? histLogs;
    private DateTime histLogsAt = DateTime.MinValue;
    private int histSelectedLog;
    private bool histImporting;
    private string histImportStatus = string.Empty;
    private DateTime copiedDiscordUntil = DateTime.MinValue;
    private List<(TimeSpan Offset, string Player, bool IsWipe, DeathRecap? Recap)>? deathWavePopup;
    private Vector2 deathWaveAnchor;
    private bool restoredGeometry;
    private bool geometryDirty;

    private readonly Dictionary<string, Vector4> colours = new(StringComparer.Ordinal);
    private Snapshot? coloursFor;
    private bool coloursTeams;

    private Task<FightAbilities>? abilities;
    private Snapshot? abilitiesFor;
    private FightAbilities? reportedRecording;
    private string noLog = string.Empty;
    private CancellationTokenSource? cancel;

    private readonly HashSet<string> expanded = new(StringComparer.Ordinal);

    private enum PvpSort { Damage, Taken, Healed, Kills, Deaths, Assists, Objective, Grade, Name }
    private int pvpTeamFilter = -1;
    private PvpSort pvpSort = PvpSort.Damage;
    private bool pvpSortAsc;

    private static float RailWidth => 232f * Chrome.Scale;
    private static float FooterHeight => 32f * Chrome.TextScale;
    private static float PlayerRowHeight => 36f * Chrome.TextScale;

    internal Action? OpenLogImport { get; set; }

    internal BreakdownWindow(Configuration config, History history, Func<string> localName)
        : base("DesMeter Breakdown###DesMeterBreakdown",
               ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse
               | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar
               | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.config = config;
        this.history = history;
        this.localName = localName;
        this.RespectCloseHotkey = true;
    }

    public override bool DrawConditions()
        => Plugin.ClientState.IsLoggedIn
        && !Plugin.GameGui.GameUiHidden
        && !Plugin.Condition[ConditionFlag.BetweenAreas]
        && !Plugin.Condition[ConditionFlag.BetweenAreas51]
        && !Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
        && !Plugin.Condition[ConditionFlag.OccupiedInEvent]
        && !Plugin.Condition[ConditionFlag.OccupiedInQuestEvent]
        && !Plugin.Condition[ConditionFlag.WatchingCutscene]
        && !Plugin.Condition[ConditionFlag.WatchingCutscene78];

    internal void ShowHistory()
    {
        this.showHistory = true;
        this.showCompare = false;
        this.minimized = false;
        this.IsOpen = true;
    }

    internal void Show(Snapshot from, string player)
    {
        this.snapshot = from;
        this.who = player;
        this.showHistory = false;
        this.showCompare = false;
        this.showDeathRecap = false;
        this.damageByTarget = false;
        this.minimized = false;
        this.IsOpen = true;

        if (!ReferenceEquals(this.abilitiesFor, from))
        {
            this.cancel?.Cancel();
            this.cancel = new CancellationTokenSource();
            this.abilitiesFor = from;
            this.expanded.Clear();
            this.pvpTeamFilter = -1;
            this.pvpSort = PvpSort.Damage;
            this.pvpSortAsc = false;

            this.noLog = string.IsNullOrEmpty(from.LogFile) ? LogAnchor.Diagnose() : string.Empty;

            this.abilities = from.Title == "Overall" || IsPvp(from) || string.IsNullOrEmpty(from.LogFile)
                ? null
                : LogReader.ReadAsync(from, this.localName(), this.cancel.Token);
        }

        if ((from.Rows.Find(r => r.Name == this.who) is not { } picked || IinactLink.IsNpc(picked))
            && from.Rows.Find(r => r.IsSelf) is { } selfRow)
            this.who = selfRow.Name;
    }

    public override void PreDraw()
    {
        Neon.Push();
        this.scaler.PreDraw(this.minimized);

        if (!this.restoredGeometry && !this.minimized)
        {
            this.restoredGeometry = true;
            if (this.config.BreakdownWindowSize.X >= 400f && this.config.BreakdownWindowSize.Y >= 300f)
                ImGui.SetNextWindowSize(this.config.BreakdownWindowSize, ImGuiCond.Always);
            if (this.config.BreakdownWindowPos.X > 0f || this.config.BreakdownWindowPos.Y > 0f)
                ImGui.SetNextWindowPos(this.config.BreakdownWindowPos, ImGuiCond.Always);
        }
    }

    public override void OnClose()
    {
        if (this.geometryDirty)
        {
            this.geometryDirty = false;
            this.config.Save();
        }
    }

    public override void PostDraw() => Neon.Pop();

    public override void Draw()
    {
        using var surface = Chrome.PushSurface();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        this.scaler.Record(size, this.minimized);

        if (!this.minimized && size.X >= 400f && size.Y >= 300f)
        {
            if (Vector2.DistanceSquared(this.config.BreakdownWindowSize, size) > 4f
                || Vector2.DistanceSquared(this.config.BreakdownWindowPos, pos) > 4f)
            {
                this.config.BreakdownWindowSize = size;
                this.config.BreakdownWindowPos = pos;
                this.geometryDirty = true;
            }
            else if (this.geometryDirty && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                this.geometryDirty = false;
                this.config.Save();
            }
        }

        Chrome.PaintShell(pos, size);

        if (this.minimized)
        {
            var min = true;
            if (Chrome.WindowHeader(this.HeaderTitle, null, ref min, out _, out _))
                this.IsOpen = false;
            this.minimized = min;
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        var showRail = !this.showHistory && !this.showCompare && !(this.snapshot is { Scoreboard: not null } && IsPvp(this.snapshot));
        var stroke = MathF.Max(1f, Chrome.Scale);
        var railW = showRail ? RailWidth : 0f;

        if (showRail)
        {

            draw.AddRectFilled(
                pos + new Vector2(stroke, stroke),
                new Vector2(pos.X + railW, pos.Y + size.Y - stroke),
                Neon.U(Neon.Panel),
                MathF.Max(0f, Chrome.WindowRounding - stroke),
                ImDrawFlags.RoundCornersLeft);
            draw.AddRectFilled(
                new Vector2(pos.X + railW, pos.Y + stroke),
                new Vector2(pos.X + railW + stroke, pos.Y + size.Y - stroke),
                Neon.U(Neon.Edge));

            this.DrawRail(pos, railW, size.Y);
        }

        var padR = Chrome.Pad;
        var rightLocalX = showRail ? railW + stroke : 0f;
        var rightW = MathF.Max(160f, size.X - rightLocalX);
        var headerH = Chrome.HeaderHeight;
        var rightPos = new Vector2(pos.X + rightLocalX, pos.Y);

        using (Chrome.PushTitleFont())
        {
            var title = this.HeaderTitle;
            var titleH = ImGui.GetTextLineHeight();
            Chrome.TrackedCaps(new Vector2(rightPos.X + padR, pos.Y + (headerH - titleH) * 0.5f),
                               title, Neon.Accent, tracking: 0.08f);
        }

        var btnBox = Chrome.HeaderButtonBox;
        var closeLocalX = size.X - padR - btnBox;
        var minLocalX = closeLocalX - 4f * Chrome.Scale - btnBox;
        var histLocalX = minLocalX - 6f * Chrome.Scale - btnBox;
        var cmpLocalX = histLocalX - 4f * Chrome.Scale - btnBox;
        var copyLocalX = cmpLocalX - 4f * Chrome.Scale - btnBox;
        var btnLocalY = MathF.Round((headerH - btnBox) * 0.5f);

        if (!this.showHistory && !this.showCompare && this.snapshot is { Rows.Count: > 0 } copySnap)
        {
            var copied = DateTime.UtcNow < this.copiedDiscordUntil;
            ImGui.SetCursorPos(new Vector2(copyLocalX, btnLocalY));
            if (Chrome.IconPill("##dm_bd_copy", FontAwesomeIcon.Copy, btnBox, copied ? Neon.Green : Neon.Accent, subtle: !copied))
            {
                var md = copySnap.Scoreboard is { } sb && IsPvp(copySnap)
                    ? DiscordExport.FormatPvp(sb, this.config, this.localName())
                    : DiscordExport.FormatMeter(copySnap, Metric.Damage, this.config, new MeterSettings(), this.localName());
                ImGui.SetClipboardText(md);
                this.copiedDiscordUntil = DateTime.UtcNow.AddSeconds(2.0);
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(copied ? "Copied for Discord!" : "Copy summary for Discord");
        }

        if (this.snapshot is not null && !IsPvp(this.snapshot))
        {
            ImGui.SetCursorPos(new Vector2(cmpLocalX, btnLocalY));
            if (Chrome.IconPill("##dm_bd_cmp", FontAwesomeIcon.Columns, btnBox, Neon.Accent, subtle: !this.showCompare))
            {
                this.showCompare = !this.showCompare;
                if (this.showCompare)
                {
                    this.showHistory = false;
                    this.EnsureCompareTarget();
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(this.showCompare ? "Back to breakdown" : "Compare pulls / players");
        }

        ImGui.SetCursorPos(new Vector2(histLocalX, btnLocalY));
        if (Chrome.IconPill("##dm_bd_hist", FontAwesomeIcon.History, btnBox, Neon.Accent, subtle: !this.showHistory))
        {
            this.showHistory = !this.showHistory;
            if (this.showHistory) this.showCompare = false;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(this.showHistory ? "Back to encounter breakdown" : "Pull progression & battle history");

        ImGui.SetCursorPos(new Vector2(minLocalX, btnLocalY));
        if (Chrome.IconPill("##dm_bd_min", FontAwesomeIcon.ChevronUp, btnBox, Neon.Accent, subtle: true))
            this.minimized = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Minimize");

        ImGui.SetCursorPos(new Vector2(closeLocalX, btnLocalY));
        if (Chrome.IconPill("##dm_bd_close", FontAwesomeIcon.Times, btnBox, Neon.Accent, subtle: true))
            this.IsOpen = false;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Close");

        Chrome.Rule(new Vector2(rightPos.X + padR, pos.Y + headerH), rightW - padR * 2f);

        var bodyTop = headerH + padR * 0.75f;
        var bodyH = MathF.Max(40f, size.Y - bodyTop - FooterHeight - padR * 0.5f);
        ImGui.SetCursorPos(new Vector2(rightLocalX + padR, bodyTop));
        if (ImGui.BeginChild("##dm_bd_middle", new Vector2(rightW - padR * 2f, bodyH), false))
        {
            if (this.showHistory)
                this.DrawHistoryView();
            else if (this.showCompare)
                this.DrawCompareView();
            else if (this.snapshot is not { Rows.Count: > 0 } snap)
                ImGui.TextColored(Neon.Dim, "Double-click a bar on the meter to inspect a player, or open History above.");
            else
                this.DrawDetail(snap);
        }
        ImGui.EndChild();

        this.DrawFooter(new Vector2(rightPos.X, pos.Y + size.Y - FooterHeight), rightW);
    }

    private string HeaderTitle
        => this.showHistory
            ? "Pull Progression & History"
            : this.showCompare
                ? "Pull & Player Compare"
                : this.snapshot is null
                    ? "Breakdown"
                    : this.snapshot.Scoreboard is { } sb && IsPvp(this.snapshot)
                        ? $"{sb.Mode} Scoreboard"
                        : this.who.Length > 0 ? this.Display(this.who) : "Pick a player";

    private void DrawRail(Vector2 pos, float railW, float totalH)
    {
        var s = Chrome.Scale;
        var pad = Chrome.Pad;
        var railPadX = pad * 0.75f;
        var rowW = railW - railPadX * 2f;

        ImGui.SetCursorPos(Vector2.Zero);
        if (ImGui.BeginChild("##dm_bd_rail", new Vector2(railW, totalH), false, ImGuiWindowFlags.NoScrollbar))
        {
            var y = pos.Y + pad;
            var what = this.snapshot is null
                ? "No encounter"
                : string.IsNullOrEmpty(this.snapshot.Title) ? "Encounter" : this.snapshot.Title;

            using (Chrome.PushTitleFont())
            {
                Chrome.TextAt(new Vector2(pos.X + railPadX, y), Chrome.Fit(what, rowW), Neon.Body);
                y += ImGui.GetTextLineHeight() + 2f * s;
            }

            using (Chrome.PushLabelFont())
            {
                if (this.snapshot is { Zone.Length: > 0 } snap)
                    Chrome.TextAt(new Vector2(pos.X + railPadX, y), Chrome.Fit(snap.Zone, rowW), Neon.Dim);
                y += ImGui.GetTextLineHeight() + 10f * s;
            }

            Chrome.Rule(new Vector2(pos.X + railPadX, y), rowW);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + railPadX, y + 8f * s));

            if (this.snapshot is { Rows.Count: > 0 } sSnap)
            {
                var total = 0d;
                foreach (var r in sSnap.Rows)
                    if (!IinactLink.IsNpc(r)) total += r.Damage;

                foreach (var row in sSnap.Rows)
                {
                    if (IinactLink.IsNpc(row)) continue;
                    ImGui.SetCursorPosX(railPadX);
                    if (this.PlayerRow(row, row.Name == this.who, rowW, total))
                        this.who = row.Name;
                }
            }
        }
        ImGui.EndChild();
    }

    private bool PlayerRow(MeterRow row, bool active, float width, double total)
    {
        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var rowH = PlayerRowHeight;

        var clicked = ImGui.InvisibleButton($"##player{row.Name}", new Vector2(width, rowH));
        var hovered = ImGui.IsItemHovered();

        var accent = Neon.Accent;
        var rounding = 8f * s;

        if (active)
        {
            var flicker = 0.70f + 0.30f * Neon.Flicker();
            draw.AddRectFilled(origin, origin + new Vector2(width, rowH),
                               Neon.U(accent with { W = 0.14f }), rounding);
            var barW = MathF.Max(3f, 3f * s);
            var barPad = 6f * s;
            draw.AddRectFilled(
                new Vector2(origin.X, origin.Y + barPad),
                new Vector2(origin.X + barW, origin.Y + rowH - barPad),
                Neon.U(accent with { W = flicker }), 999f);
        }
        else if (hovered)
        {
            draw.AddRectFilled(origin, origin + new Vector2(width, rowH),
                               Neon.U(Neon.WellHover), rounding);
        }

        var icon = 22f * ts;
        JobIcons.Draw(row.Job, new Vector2(origin.X + 8f * ts, origin.Y + (rowH - icon) * 0.5f), icon);

        var share = total > 0 ? $"{row.Damage / total * 100:N1}%" : string.Empty;
        var shareWidth = 0f;

        using (Chrome.PushLabelFont())
        {
            if (share.Length > 0)
            {
                var size = ImGui.CalcTextSize(share);
                shareWidth = size.X + 10f * ts;
                Chrome.TextAt(new Vector2(origin.X + width - size.X - 8f * ts, origin.Y + (rowH - size.Y) * 0.5f),
                              share, Neon.Dim);
            }
        }

        var railDisp = this.Display(row.Name);
        var railMistakes = this.abilities is { IsCompletedSuccessfully: true } rt && rt.Result.Problem is null
                        && rt.Result.Mistakes.TryGetValue(railDisp, out var rml)
                        ? rml
                        : null;
        if (railMistakes is { Count: > 0 })
        {
            var hasDd = false;
            foreach (var m in railMistakes) if (m.Kind == "Damage Down") { hasDd = true; break; }
            var mCol = hasDd ? Neon.Red : Neon.Amber;
            using (Chrome.PushLabelFont())
            {
                var labelH = ImGui.GetTextLineHeight();
                var iconSize = labelH * 0.92f;
                string warnGlyph;
                ImFontPtr iconFont;
                float glyphW;
                using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                {
                    iconFont = ImGui.GetFont();
                    warnGlyph = FontAwesomeIcon.ExclamationTriangle.ToIconString();
                    glyphW = ImGui.CalcTextSize(warnGlyph).X * (iconSize / MathF.Max(1f, ImGui.GetFontSize()));
                }
                var countStr = railMistakes.Count > 1 ? railMistakes.Count.ToString() : string.Empty;
                var countW = countStr.Length > 0 ? ImGui.CalcTextSize(countStr).X + 2f * ts : 0f;
                var badgeW = glyphW + countW + 8f * ts;
                var bx = origin.X + width - shareWidth - badgeW - 2f * ts;
                draw.AddText(iconFont, iconSize, new Vector2(bx, origin.Y + (rowH - iconSize) * 0.5f), Neon.U(mCol), warnGlyph);
                if (countStr.Length > 0)
                    Chrome.TextAt(new Vector2(bx + glyphW + 2f * ts, origin.Y + (rowH - labelH) * 0.5f), countStr, mCol);
                shareWidth += badgeW;
            }
        }

        var nameX = origin.X + 36f * ts;
        var shownName = DiscordExport.DisplayName(row.Name, row.Job, row.IsSelf, this.localName(), this.config.AnonymizeNames);
        var label = Chrome.Fit(shownName, MathF.Max(20f, origin.X + width - shareWidth - nameX - 6f * ts));
        var line = ImGui.CalcTextSize(label);
        Chrome.TextAt(new Vector2(nameX, origin.Y + (rowH - line.Y) * 0.5f), label,
                      active ? accent : hovered ? Neon.Body : Neon.Dim);

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + rowH + 3f * s));
        return clicked;
    }

    private void DrawFooter(Vector2 origin, float width)
    {
        var pad = Chrome.Pad;
        Chrome.Rule(new Vector2(origin.X + pad, origin.Y), width - pad * 2f);

        if (this.snapshot is not { } snap) return;

        var parts = new List<string>(4) { string.IsNullOrEmpty(snap.Title) ? "Encounter" : snap.Title, snap.Duration };
        if (!string.IsNullOrEmpty(snap.Zone)) parts.Add(snap.Zone);
        parts.Add(snap.CapturedAt.ToString("HH:mm"));

        using (Chrome.PushLabelFont())
        {
            var y = origin.Y + (FooterHeight - ImGui.GetTextLineHeight()) * 0.5f;
            Chrome.TextAt(new Vector2(origin.X + pad, y),
                          Chrome.Fit(string.Join("  ·  ", parts), width - pad * 2f),
                          Neon.Dim);
        }
    }

    private enum View { Damage, Rdps, Healing, Mitigation, Taken }

    private View view = View.Damage;

    private static readonly (View View, string Label)[] Pies =
    {
        (View.Damage, "Damage done"),
        (View.Rdps, "rDPS (Beta)"),
        (View.Healing, "Healing done"),
        (View.Mitigation, "Mitigation"),
        (View.Taken, "Damage taken"),
    };

    private double ValueOf(MeterRow row, View view)
    {
        if (view == View.Rdps)
        {
            if (this.abilities is { IsCompletedSuccessfully: true } t
                && t.Result.Rdps.TryGetValue(this.Display(row.Name), out var s))
                return Math.Max(0, row.Damage + s.BuffsGiven - s.BuffsReceived);
            return row.Damage;
        }

        if (view == View.Mitigation)
        {
            if (this.abilities is { IsCompletedSuccessfully: true } t
                && t.Result.Mitigation.TryGetValue(this.Display(row.Name), out var list))
            {
                var sum = 0d;
                foreach (var l in list) sum += l.Amount;
                return sum;
            }
            return 0;
        }

        return view switch
        {
            View.Healing => row.Healed,
            View.Taken => row.DamageTaken,
            _ => row.Damage,
        };
    }

    private string Display(string name)
    {
        if (name != "YOU") return name;

        var mine = this.localName();
        return mine.Length > 0 ? mine : name;
    }

    private static bool IsPvp(Snapshot s)
        => s.Pvp || s.TeamMode != 0 || s.Title is "Frontline" or "Crystalline Conflict" or "Rival Wings" or "PvP";

    private void DrawDetail(Snapshot snap)
    {
        if (IsPvp(snap))
        {
            this.DrawPvpDetail(snap);
            return;
        }

        var row = snap.Rows.Find(r => r.Name == this.who);
        if (row is null)
        {
            Chrome.BeginCard();
            ImGui.TextColored(Neon.Dim, "Pick someone on the left.");
            Chrome.EndCard();
            return;
        }

        this.DrawSummaryCard(snap, row);

        this.DrawBuffContributionsCard(row);

        Chrome.BeginCard();
        this.DrawPies(snap, row.Name);
        Chrome.EndCard();

        this.DrawTimelineCard(snap, row);

        Chrome.BeginCard();
        var dispName = this.Display(row.Name);
        FightAbilities? readyFight = this.abilities is { IsCompletedSuccessfully: true } ft && ft.Result.Problem is null
            ? ft.Result
            : null;
        var hasRecaps = readyFight is not null
                     && readyFight.DeathRecaps.TryGetValue(dispName, out var recList)
                     && recList.Count > 0;
        var hasMistakes = readyFight is not null
                       && readyFight.Mistakes.TryGetValue(dispName, out var misList)
                       && misList.Count > 0;
        var hasTargets = readyFight is not null
                      && readyFight.TargetSplits.TryGetValue(dispName, out var tgtList)
                      && tgtList.Count > 1;

        var cardLabel = this.showDeathRecap && hasRecaps
            ? "Death Recap"
            : this.showMistakes && hasMistakes
                ? "Damage Down & Vuln Recap"
                : this.view == View.Rdps
                    ? "Party rDPS"
                    : this.view == View.Damage && this.damageByTarget
                        ? "Damage by Target"
                        : Pies[(int)this.view].Label;
        Chrome.SectionLabel(cardLabel);

        var onSpecialTab = (this.showDeathRecap && hasRecaps) || (this.showMistakes && hasMistakes);
        if (this.view == View.Rdps && !onSpecialTab)
        {
            ImGui.SameLine(0f, 10f * Chrome.Scale);
            using (Chrome.PushLabelFont())
                ImGui.TextColored(Neon.Amber, "Beta: Might be slightly different from FFLogs");
        }
        else if (this.view == View.Damage && hasTargets)
        {
            ImGui.SameLine(0f, 14f * Chrome.Scale);
            if (Chrome.NeonButton("By Ability##dm_by_ab", !this.damageByTarget && !onSpecialTab ? Neon.Accent : Neon.Dim, primary: !this.damageByTarget && !onSpecialTab))
            {
                this.damageByTarget = false;
                this.showDeathRecap = false;
                this.showMistakes = false;
            }
            ImGui.SameLine(0f, 6f * Chrome.Scale);
            if (Chrome.NeonButton("By Target##dm_by_tgt", this.damageByTarget && !onSpecialTab ? Neon.Accent : Neon.Dim, primary: this.damageByTarget && !onSpecialTab))
            {
                this.damageByTarget = true;
                this.showDeathRecap = false;
                this.showMistakes = false;
            }
        }

        if (hasRecaps)
        {
            ImGui.SameLine(0f, 10f * Chrome.Scale);
            var recCount = readyFight!.DeathRecaps[dispName].Count;
            if (Chrome.NeonButton($"Death Recap ({recCount})##dm_drecap", this.showDeathRecap ? Neon.Red : Neon.Dim, primary: this.showDeathRecap))
            {
                this.showDeathRecap = !this.showDeathRecap;
                if (this.showDeathRecap) this.showMistakes = false;
            }
        }

        if (hasMistakes)
        {
            ImGui.SameLine(0f, 6f * Chrome.Scale);
            var misCount = readyFight!.Mistakes[dispName].Count;
            var hasDd = false;
            foreach (var m in readyFight.Mistakes[dispName]) if (m.Kind == "Damage Down") { hasDd = true; break; }
            var btnCol = this.showMistakes ? (hasDd ? Neon.Red : Neon.Amber) : Neon.Dim;
            if (Chrome.NeonButton($"DD / Vulns ({misCount})##dm_mistakes", btnCol, primary: this.showMistakes))
            {
                this.showMistakes = !this.showMistakes;
                if (this.showMistakes) this.showDeathRecap = false;
            }
        }

        ImGui.Spacing();
        if (this.showDeathRecap && hasRecaps)
            this.DrawDeathRecap(readyFight!.DeathRecaps[dispName]);
        else if (this.showMistakes && hasMistakes)
            this.DrawMistakesRecap(readyFight!.Mistakes[dispName]);
        else if (this.view == View.Rdps)
            this.DrawPartyRdps(snap);
        else if (this.view == View.Damage && this.damageByTarget && readyFight is not null)
            this.DrawTargetSplit(snap, row, readyFight);
        else
            this.DrawAbilities(snap, row);
        Chrome.EndCard();
    }

    private void DrawSummaryCard(Snapshot snap, MeterRow row)
    {
        var s = Chrome.Scale;
        var dl = ImGui.GetWindowDrawList();
        var dispName = this.Display(row.Name);
        var jobCol = this.ColourOf(row);

        FightAbilities? fight = this.abilities is { IsCompletedSuccessfully: true } t && t.Result.Problem is null
            ? t.Result
            : null;

        RdpsSummary? rdps = null;
        if (fight is not null) fight.Rdps.TryGetValue(dispName, out rdps);

        double? gcdUptime = null;
        if (fight is not null && fight.GcdUptime.TryGetValue(dispName, out var upVal))
            gcdUptime = upVal;

        var seconds = fight is not null && fight.Seconds > 0 ? fight.Seconds : Math.Max(1.0, snap.DurationSeconds);

        Chrome.BeginCard();
        Chrome.SectionLabel("Summary");
        ImGui.SameLine(0f, 10f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "(Figures may differ slightly from FFLogs)");

        ImGui.Dummy(new Vector2(0f, 6f * s));

        var innerW = Chrome.CardInnerWidth;
        var gap = 10f * s;
        var tileW = (innerW - gap * 3f) / 4f;
        var tileH = 74f * s;
        var rowOrigin = ImGui.GetCursorScreenPos();

        var t0 = rowOrigin;
        var pvePb = row.IsSelf ? PersonalBests.GetPve(snap.Zone, snap.Title, row.Job) : null;
        var isPvePb = pvePb is not null && snap.Killed && row.Dps >= pvePb.BestDps * 0.999;
        DrawHeroTile(dl, t0, tileW, tileH, jobCol,
                     "DPS", Format.Short(row.Dps), Neon.Body,
                     $"{Format.Short(row.Damage)}  ·  {row.DamagePct:N1}% share",
                     badge: isPvePb ? "PB" : null,
                     badgeCol: new Vector4(1.00f, 0.82f, 0.25f, 1f));
        if (pvePb is not null && ImGui.IsMouseHoveringRect(t0, t0 + new Vector2(tileW, tileH)))
            ImGui.SetTooltip($"Personal Best on {snap.Title} ({row.Job}):\n{Format.Short(pvePb.BestDps)} DPS  ·  {Format.Short(pvePb.BestRdps)} rDPS  ({pvePb.Kills} kill{(pvePb.Kills == 1 ? "" : "s")})");

        var t1 = new Vector2(t0.X + tileW + gap, rowOrigin.Y);
        var rdpsRate = rdps is not null
            ? Math.Max(0, row.Dps + ((rdps.BuffsGiven - rdps.BuffsReceived) / seconds))
            : (double?)null;
        var rdpsValue = rdpsRate is { } rr ? Format.Short(rr) : "-";
        var rdpsSub = rdps is null
            ? "Calculating..."
            : rdps.BuffsGiven > 0 && rdps.BuffsReceived > 0
                ? $"+{Format.Short(rdps.BuffsGiven)}  /  -{Format.Short(rdps.BuffsReceived)}"
                : rdps.BuffsGiven > 0
                    ? $"+{Format.Short(rdps.BuffsGiven)} given"
                    : rdps.BuffsReceived > 0
                        ? $"-{Format.Short(rdps.BuffsReceived)} received"
                        : "No external buffs";
        DrawHeroTile(dl, t1, tileW, tileH, Neon.Accent,
                     "rDPS", rdpsValue, Neon.Accent,
                     rdpsSub, badge: "BETA", badgeCol: Neon.Amber,
                     subCol: rdps is { BuffsGiven: > 0 } && rdps.BuffsReceived <= 0 ? Neon.Green : Neon.Dim);
        if (ImGui.IsMouseHoveringRect(t1, t1 + new Vector2(tileW, tileH)))
            ImGui.SetTooltip("Beta: Might be slightly different from FFLogs.");

        var t2 = new Vector2(t1.X + tileW + gap, rowOrigin.Y);
        var upCol = gcdUptime is null ? Neon.Dim
                  : gcdUptime.Value >= 95.0 ? Neon.Green
                  : gcdUptime.Value >= 85.0 ? Neon.Amber
                  : Neon.Red;
        var upText = gcdUptime is { } u ? $"{u:N1}%" : "-";
        var upSub = gcdUptime is null ? "Requires fight log" : "Targetable GCD roll";
        DrawHeroTile(dl, t2, tileW, tileH, upCol,
                     "GCD Uptime", upText, upCol,
                     upSub, progress: gcdUptime is { } p ? (float)(p / 100.0) : null);

        var t3 = new Vector2(t2.X + tileW + gap, rowOrigin.Y);
        (int Effective, int Wipe) deathSplit = default;
        var hasDeathSplit = fight is not null && fight.Deaths.TryGetValue(dispName, out deathSplit);
        var shownDeaths = this.config.ExcludeWipeDeaths && hasDeathSplit ? deathSplit.Effective : row.Deaths;
        var wipeDeaths = hasDeathSplit ? deathSplit.Wipe : 0;

        List<MistakeEvent>? playerMistakes = null;
        var ddCount = 0;
        var vulnCount = 0;
        if (fight is not null && fight.Mistakes.TryGetValue(dispName, out playerMistakes))
        {
            foreach (var m in playerMistakes)
            {
                if (m.Kind == "Damage Down") ddCount++;
                else vulnCount++;
            }
        }

        string? mistakeBadge = ddCount > 0 && vulnCount > 0 ? $"{ddCount} DD · {vulnCount} V"
                             : ddCount > 0 ? $"{ddCount} DD"
                             : vulnCount > 0 ? $"{vulnCount} Vuln"
                             : null;
        Vector4? mistakeBadgeCol = ddCount > 0 ? Neon.Red : vulnCount > 0 ? Neon.Amber : null;

        var isHealerLike = row.Hps > row.Dps * 0.35 && row.Healed > 0;
        var t3TopCol = shownDeaths > 0 ? Neon.Red : ddCount > 0 ? Neon.Red : vulnCount > 0 ? Neon.Amber : isHealerLike ? Neon.Green : Neon.EdgeStrong;
        var t3Label = isHealerLike ? "Healing" : "Survival";
        var t3Val = isHealerLike
            ? $"{Format.Short(row.Hps)} HPS"
            : shownDeaths == 0 ? "0 Deaths" : shownDeaths == 1 ? "1 Death" : $"{shownDeaths} Deaths";
        var t3ValCol = isHealerLike ? Neon.Body : (shownDeaths == 0 ? Neon.Green : Neon.Red);
        var t3Sub = !isHealerLike && this.config.ExcludeWipeDeaths && wipeDeaths > 0
            ? $"+{wipeDeaths} wipe excluded"
            : row.Healed > 0
                ? $"{Format.Short(row.Healed)} heal  ·  {row.OverHealPct:N0}% OH"
                : $"{Format.Short(row.DamageTaken)} dmg taken";
        DrawHeroTile(dl, t3, tileW, tileH, t3TopCol,
                     t3Label, t3Val, t3ValCol, t3Sub,
                     badge: mistakeBadge, badgeCol: mistakeBadgeCol);

        var hasSurvTip = (fight is { DeathOrder.Count: > 0 }) || (playerMistakes is { Count: > 0 });
        if (hasSurvTip && ImGui.IsMouseHoveringRect(t3, t3 + new Vector2(tileW, tileH)))
        {
            ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.055f, 0.055f, 0.065f, 0.99f));
            ImGui.PushStyleColor(ImGuiCol.Border, Neon.EdgeStrong);
            ImGui.BeginTooltip();
            ImGui.PopStyleColor(2);

            if (playerMistakes is { Count: > 0 })
            {
                ImGui.TextColored(ddCount > 0 ? Neon.Red : Neon.Amber, $"Mistakes ({playerMistakes.Count})");
                ImGui.Separator();
                foreach (var m in playerMistakes)
                {
                    var stamp = $"{(int)m.FightOffset.TotalMinutes:00}:{m.FightOffset.Seconds:00}";
                    var stackTag = m.Stacks > 1 ? $" x{m.Stacks}" : string.Empty;
                    var causeTag = !string.IsNullOrEmpty(m.Ability)
                        ? $"  <-  {m.Ability}" + (!string.IsNullOrEmpty(m.Source) ? $" ({m.Source})" : string.Empty)
                        : !string.IsNullOrEmpty(m.Source) ? $" ({m.Source})" : string.Empty;
                    ImGui.TextColored(m.Kind == "Damage Down" ? Neon.Red : Neon.Amber,
                                      $"{stamp}  {m.Kind}{stackTag}{causeTag}");
                }
                if (fight is { DeathOrder.Count: > 0 })
                    ImGui.Dummy(new Vector2(0f, 6f * s));
            }

            if (fight is { DeathOrder.Count: > 0 })
            {
                ImGui.TextUnformatted(fight.IsWipe ? "Death Order (Wipe)" : "Death Order");
                ImGui.Separator();
                for (var i = 0; i < fight.DeathOrder.Count; i++)
                {
                    var (off, whoDied, isWipeDeath) = fight.DeathOrder[i];
                    var stamp = $"{(int)off.TotalMinutes:00}:{off.Seconds:00}";
                    var line = $"#{i + 1}  {stamp}  {whoDied}{(isWipeDeath ? "  (wipe)" : "")}";
                    ImGui.TextColored(isWipeDeath ? Neon.Dim : Neon.Body, line);
                }
            }
            ImGui.EndTooltip();
        }

        ImGui.Dummy(new Vector2(innerW, tileH));
        ImGui.Dummy(new Vector2(0f, 8f * s));

        var ruleAt = ImGui.GetCursorScreenPos();
        Chrome.Rule(ruleAt, innerW);
        ImGui.Dummy(new Vector2(0f, 8f * s));

        var stripOrigin = ImGui.GetCursorScreenPos();
        var stripH = 38f * s;

        DrawMiniBarStat(dl, stripOrigin, tileW, "CRIT", $"{row.CritPct:N1}%",
                        Math.Clamp((float)(row.CritPct / 100.0), 0f, 1f), Neon.Accent);

        DrawMiniBarStat(dl, new Vector2(stripOrigin.X + tileW + gap, stripOrigin.Y), tileW,
                        "DIRECT HIT", $"{row.DirectHitPct:N1}%",
                        Math.Clamp((float)(row.DirectHitPct / 100.0), 0f, 1f), Neon.Blue);

        var c3 = new Vector2(stripOrigin.X + (tileW + gap) * 2f, stripOrigin.Y);
        using (Chrome.PushLabelFont())
            Chrome.TrackedCaps(c3, "TAKEN / HEALS IN", Neon.Dim, tracking: 0.08f);
        var c3Y = c3.Y + 15f * s;
        var takenLine = $"{Format.Short(row.DamageTaken)} dmg  ·  {Format.Short(row.HealsTaken)} heal";
        Chrome.TextAt(new Vector2(c3.X, c3Y), Chrome.Fit(takenLine, tileW), Neon.Body);

        var c4 = new Vector2(stripOrigin.X + (tileW + gap) * 3f, stripOrigin.Y);
        using (Chrome.PushLabelFont())
            Chrome.TrackedCaps(c4, "BIGGEST HIT", Neon.Dim, tracking: 0.08f);
        var c4Y = c4.Y + 14f * s;
        if (string.IsNullOrEmpty(row.MaxHit))
        {
            Chrome.TextAt(new Vector2(c4.X, c4Y), "-", Neon.Dim);
        }
        else
        {
            var (hitName, hitAmtText) = Abilities.Split(row.MaxHit);
            var amtFormatted = double.TryParse(hitAmtText, System.Globalization.NumberStyles.Float,
                                               System.Globalization.CultureInfo.InvariantCulture, out var amtVal)
                ? Format.Short(amtVal)
                : hitAmtText;
            var iconSize = 20f * s;
            var drawn = Abilities.Icon(dl, new Vector2(c4.X, c4Y), iconSize, hitName);
            var textX = c4.X + (drawn > 0f ? drawn + 6f * s : 0f);
            var textY = c4Y + (iconSize - ImGui.GetTextLineHeight()) * 0.5f;
            var bigText = string.IsNullOrEmpty(amtFormatted) ? hitName : $"{amtFormatted} {hitName}";
            Chrome.TextAt(new Vector2(textX, textY), Chrome.Fit(bigText, MathF.Max(20f, tileW - (textX - c4.X))), Neon.Body);
        }

        ImGui.Dummy(new Vector2(innerW, stripH));
        Chrome.EndCard();
    }

    private static void DrawHeroTile(
        ImDrawListPtr dl, Vector2 min, float width, float height, Vector4 topBarCol,
        string label, string value, Vector4 valueCol, string subline,
        string? badge = null, Vector4? badgeCol = null, Vector4? subCol = null, float? progress = null)
    {
        var s = Chrome.Scale;
        var max = new Vector2(min.X + width, min.Y + height);
        var rounding = 8f * s;
        var padX = 10f * s;

        dl.AddRectFilled(min, max, Neon.U(Neon.Bezel), rounding);
        dl.AddRect(min, max, Neon.U(Neon.Edge), rounding, ImDrawFlags.None, MathF.Max(1f, s));

        var barInset = 10f * s;
        dl.AddRectFilled(
            new Vector2(min.X + barInset, min.Y + 1f),
            new Vector2(max.X - barInset, min.Y + 3f * s),
            Neon.U(topBarCol with { W = 0.85f }), 999f);

        using (Chrome.PushLabelFont())
        {
            Chrome.TrackedCaps(new Vector2(min.X + padX, min.Y + 9f * s), label, Neon.Dim, tracking: 0.08f);

            if (!string.IsNullOrEmpty(badge))
            {
                var bc = badgeCol ?? Neon.Amber;
                var bSize = ImGui.CalcTextSize(badge);
                var bPadX = 5f * s;
                var bPadY = 1.5f * s;
                var bMin = new Vector2(max.X - padX - bSize.X - bPadX * 2f, min.Y + 7.5f * s);
                var bMax = new Vector2(max.X - padX, bMin.Y + bSize.Y + bPadY * 2f);
                dl.AddRectFilled(bMin, bMax, Neon.U(bc with { W = 0.14f }), 3f * s);
                dl.AddRect(bMin, bMax, Neon.U(bc with { W = 0.70f }), 3f * s, ImDrawFlags.None, MathF.Max(1f, s));
                dl.AddText(new Vector2(bMin.X + bPadX, bMin.Y + bPadY), Neon.U(bc), badge);
            }
        }

        using (Chrome.PushTitleFont())
        {
            var fitted = Chrome.Fit(value, width - padX * 2f);
            dl.AddText(new Vector2(min.X + padX, min.Y + 26f * s), Neon.U(valueCol), fitted);
        }

        using (Chrome.PushLabelFont())
        {
            var fitted = Chrome.Fit(subline, width - padX * 2f);
            dl.AddText(new Vector2(min.X + padX, min.Y + 49f * s), Neon.U(subCol ?? Neon.Dim), fitted);
        }

        if (progress is { } frac)
        {
            var trackMin = new Vector2(min.X + padX, max.Y - 6f * s);
            var trackMax = new Vector2(max.X - padX, max.Y - 3f * s);
            dl.AddRectFilled(trackMin, trackMax, Neon.U(Neon.Well), 999f);
            var fillW = (trackMax.X - trackMin.X) * Math.Clamp(frac, 0f, 1f);
            if (fillW > 1f)
                dl.AddRectFilled(trackMin, new Vector2(trackMin.X + fillW, trackMax.Y), Neon.U(topBarCol), 999f);
        }
    }

    private static void DrawMiniBarStat(ImDrawListPtr dl, Vector2 origin, float width, string label, string value, float frac, Vector4 barCol)
    {
        var s = Chrome.Scale;
        using (Chrome.PushLabelFont())
            Chrome.TrackedCaps(origin, label, Neon.Dim, tracking: 0.08f);

        var valW = ImGui.CalcTextSize(value).X;
        Chrome.TextAt(new Vector2(origin.X + width - valW, origin.Y - 1f * s), value, Neon.Body);

        var barY = origin.Y + 19f * s;
        var barH = 5f * s;
        dl.AddRectFilled(new Vector2(origin.X, barY), new Vector2(origin.X + width, barY + barH), Neon.U(Neon.Well), 999f);
        var fillW = width * Math.Clamp(frac, 0f, 1f);
        if (fillW > 1f)
            dl.AddRectFilled(new Vector2(origin.X, barY), new Vector2(origin.X + fillW, barY + barH), Neon.U(barCol with { W = 0.85f }), 999f);
    }

    private void DrawBuffContributionsCard(MeterRow row)
    {
        if (this.abilities is null || !this.abilities.IsCompletedSuccessfully) return;

        var fight = this.abilities.Result;
        if (fight.Problem is not null || fight.Seconds <= 0) return;

        var name = this.Display(row.Name);
        if (!fight.Rdps.TryGetValue(name, out var rdps) || rdps.ByBuffGiven.Count == 0) return;

        var seconds = Math.Max(1.0, fight.Seconds);

        Chrome.BeginCard();
        Chrome.SectionLabel("Buff Contributions Given");
        ImGui.SameLine(0f, 10f * Chrome.Scale);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Amber, "Beta: Might be slightly different from FFLogs");
        ImGui.Spacing();

        var ordered = new List<KeyValuePair<string, double>>(rdps.ByBuffGiven);
        ordered.Sort((a, b) => b.Value.CompareTo(a.Value));

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX;
        if (ImGui.BeginTable("##rdps_buffs", 4, flags))
        {
            var ts = Chrome.TextScale;
            ImGui.TableSetupColumn("Buff", ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn("Damage Added", ImGuiTableColumnFlags.WidthFixed, 110f * ts);
            ImGui.TableSetupColumn("rDPS Added", ImGuiTableColumnFlags.WidthFixed, 96f * ts);
            ImGui.TableSetupColumn("Share", ImGuiTableColumnFlags.WidthFixed, 68f * ts);
            ImGui.TableHeadersRow();

            foreach (var (buffName, dmg) in ordered)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(buffName);
                ImGui.TableNextColumn();
                RightAligned(Short(dmg));
                ImGui.TableNextColumn();
                RightAligned($"{dmg / seconds:N1}");
                ImGui.TableNextColumn();
                RightAligned(rdps.BuffsGiven > 0 ? $"{dmg / rdps.BuffsGiven * 100:N1}%" : "-");
            }

            ImGui.EndTable();
        }

        Chrome.EndCard();
    }

    private void DrawPartyRdps(Snapshot snap)
    {
        if (this.abilities is null)
        {
            ImGui.TextColored(Neon.Dim, snap.Title == "Overall"
                ? "rDPS is per pull. Open a single fight from the segment list."
                : this.noLog);
            return;
        }

        if (!this.abilities.IsCompleted)
        {
            ImGui.TextColored(Neon.Dim, "Reading the log...");
            return;
        }

        if (this.abilities.IsFaulted || this.abilities.IsCanceled)
        {
            ImGui.TextColored(Neon.Red, "Couldn't read the log for this fight.");
            return;
        }

        var fight = this.abilities.Result;
        if (fight.Problem is { } problem)
        {
            ImGui.TextColored(Neon.Dim, problem);
            return;
        }

        var seconds = Math.Max(1.0, fight.Seconds);
        var entries = new List<(MeterRow Row, RdpsSummary Summary)>(snap.Rows.Count);
        var totalRdps = 0d;
        var biggest = 0d;

        foreach (var r in snap.Rows)
        {
            if (IinactLink.IsNpc(r)) continue;
            var disp = this.Display(r.Name);
            var found = fight.Rdps.TryGetValue(disp, out var s0) ? s0 : null;
            var delta = found is not null ? found.BuffsGiven - found.BuffsReceived : 0;
            var anchored = new RdpsSummary
            {
                RawDamage = r.Damage,
                BuffsGiven = found?.BuffsGiven ?? 0,
                BuffsReceived = found?.BuffsReceived ?? 0,
            };
            entries.Add((r, anchored));
            var eff = Math.Max(0, r.Damage + delta);
            totalRdps += eff;
            biggest = Math.Max(biggest, eff);
        }

        entries.Sort((a, b) => b.Summary.RdpsDamage.CompareTo(a.Summary.RdpsDamage));

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX;
        if (!ImGui.BeginTable("##party_rdps", 7, flags)) return;

        var ts = Chrome.TextScale;
        var s = Chrome.Scale;
        ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("rDPS", ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableSetupColumn("Raw DPS", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
        ImGui.TableSetupColumn("Given", ImGuiTableColumnFlags.WidthFixed, 78f * ts);
        ImGui.TableSetupColumn("Received", ImGuiTableColumnFlags.WidthFixed, 78f * ts);
        ImGui.TableSetupColumn("Uptime", ImGuiTableColumnFlags.WidthFixed, 62f * ts);
        ImGui.TableSetupColumn("Share", ImGuiTableColumnFlags.WidthFixed, 60f * ts);
        ImGui.TableHeadersRow();

        var dl = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();

        foreach (var (r, sum) in entries)
        {
            var colour = this.ColourOf(r);
            var isSelected = r.Name == this.who;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var at = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X;
            JobIcons.Draw(r.Job, at, lineH);
            Chrome.TextAt(new Vector2(at.X + lineH + 6f * s, at.Y),
                          Chrome.Fit(this.Display(r.Name), MathF.Max(20f, w - lineH - 8f * s)),
                          isSelected ? Neon.Accent : Neon.Body);
            if (ImGui.InvisibleButton($"##rdps_row_{r.Name}", new Vector2(w, lineH)))
                this.who = r.Name;

            ImGui.TableNextColumn();
            {
                var cell = ImGui.GetCursorScreenPos();
                var room = ImGui.GetContentRegionAvail().X;
                var valText = $"{sum.RdpsDamage / seconds:N1}";
                var valW = ImGui.CalcTextSize(valText).X;
                var barRoom = MathF.Max(0f, room - valW - 10f * s);
                var barLen = biggest > 0 ? barRoom * (float)(Math.Max(0, sum.RdpsDamage) / biggest) : 0f;
                var barH = lineH * 0.62f;
                var barTop = cell.Y + (lineH - barH) * 0.5f;

                if (barLen > 0)
                    dl.AddRectFilled(new Vector2(cell.X, barTop), new Vector2(cell.X + barLen, barTop + barH),
                                     Neon.U(colour), 2f * s);
                Chrome.TextAt(new Vector2(cell.X + room - valW, cell.Y), valText, Neon.Body);
                ImGui.Dummy(new Vector2(room, lineH));
            }

            ImGui.TableNextColumn();
            RightAligned($"{sum.RawDamage / seconds:N1}");

            ImGui.TableNextColumn();
            if (sum.BuffsGiven > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Neon.Green);
                RightAligned($"+{Short(sum.BuffsGiven)}");
                ImGui.PopStyleColor();
            }
            else RightAligned("-");

            ImGui.TableNextColumn();
            if (sum.BuffsReceived > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Neon.Dim);
                RightAligned($"-{Short(sum.BuffsReceived)}");
                ImGui.PopStyleColor();
            }
            else RightAligned("-");

            ImGui.TableNextColumn();
            var dispName = this.Display(r.Name);
            RightAligned(fight.GcdUptime.TryGetValue(dispName, out var upPct) ? $"{upPct:N1}%" : "-");

            ImGui.TableNextColumn();
            RightAligned(totalRdps > 0 ? $"{sum.RdpsDamage / totalRdps * 100:N1}%" : "-");
        }

        ImGui.EndTable();
    }

    private void DrawPies(Snapshot snap, string highlight)
    {
        var s = Chrome.Scale;
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var width = Chrome.CardInnerWidth;

        var count = Pies.Length;
        var gap = 28f * s;
        var radius = MathF.Min(60f * s, MathF.Max(26f * s, (width - gap * (count - 1)) / (count * 2f)));
        var labelHeight = 24f * s;
        var rowWidth = radius * count * 2f + gap * (count - 1);
        var left = origin.X + (width - rowWidth) * 0.5f;

        for (var i = 0; i < count; i++)
        {
            var (view, label) = Pies[i];
            var centre = new Vector2(left + radius + i * (radius * 2f + gap), origin.Y + radius + 6f * s);
            var selected = view == this.view;

            var total = 0d;
            foreach (var r in snap.Rows)
                if (!IinactLink.IsNpc(r)) total += Math.Max(0, this.ValueOf(r, view));

            var hovered = this.PieHit(snap, view, centre, radius, total, out var inside);

            if (total <= 0)
            {
                dl.AddCircle(centre, radius, Neon.U(Neon.EdgeStrong), 48, 2f * s);
            }
            else
            {
                var angle = -MathF.PI / 2f;

                foreach (var r in snap.Rows)
                {
                    if (IinactLink.IsNpc(r)) continue;
                    var value = this.ValueOf(r, view);
                    if (value <= 0) continue;

                    var sweep = (float)(value / total) * MathF.PI * 2f;
                    var colour = this.ColourOf(r);
                    var picked = r.Name == highlight;
                    var under = r.Name == hovered;

                    var out_ = picked ? 6f * s : under ? 3f * s : 0f;
                    var nudge = out_ > 0
                        ? new Vector2(MathF.Cos(angle + sweep / 2f), MathF.Sin(angle + sweep / 2f)) * out_
                        : Vector2.Zero;

                    var alpha = selected ? (picked || under ? 1f : 0.62f) : (picked || under ? 0.7f : 0.32f);

                    dl.PathLineTo(centre + nudge);
                    dl.PathArcTo(centre + nudge, radius, angle, angle + sweep, 48);
                    dl.PathFillConvex(Neon.U(colour with { W = alpha }));

                    angle += sweep;
                }
            }

            using (Chrome.PushLabelFont())
            {
                var text = label.ToUpperInvariant();
                var size = ImGui.CalcTextSize(text);
                var tracked = size.X + text.Length * ImGui.GetFontSize() * 0.10f;
                var at = new Vector2(centre.X - tracked * 0.5f, centre.Y + radius + 10f * s);
                Chrome.TrackedCaps(at, text, selected ? Neon.Accent : inside ? Neon.Body : Neon.Dim, tracking: 0.10f);

                if (selected)
                    dl.AddRectFilled(
                        new Vector2(at.X, at.Y + size.Y + 4f * s),
                        new Vector2(at.X + tracked, at.Y + size.Y + 6f * s),
                        Neon.U(Neon.Accent), 999f);
            }

            if (hovered is { Length: > 0 } && snap.Rows.Find(r => r.Name == hovered) is { } over)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(this.Display(over.Name));
                ImGui.TextColored(Neon.Dim, $"{Format.Short(this.ValueOf(over, view))}   {this.ValueOf(over, view) / total * 100:N1}% of {label.ToLowerInvariant()}");
                ImGui.EndTooltip();
            }

            if (inside && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                this.view = view;
                if (hovered is { Length: > 0 }) this.who = hovered;
            }
        }

        ImGui.Dummy(new Vector2(width, radius * 2f + 12f * s + labelHeight));
    }

    private string? PieHit(Snapshot snap, View view, Vector2 centre, float radius, double total, out bool inside)
    {
        inside = false;
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)) return null;

        var d = ImGui.GetMousePos() - centre;
        if (d.LengthSquared() > radius * radius) return null;

        inside = true;
        if (total <= 0) return null;

        var a = MathF.Atan2(d.Y, d.X) + MathF.PI / 2f;
        if (a < 0) a += MathF.PI * 2f;

        var angle = 0f;

        foreach (var r in snap.Rows)
        {
            if (IinactLink.IsNpc(r)) continue;
            var value = this.ValueOf(r, view);
            if (value <= 0) continue;

            var sweep = (float)(value / total) * MathF.PI * 2f;
            if (a >= angle && a < angle + sweep) return r.Name;

            angle += sweep;
        }

        return null;
    }

    private enum Part { Whole, Hit, Ticks, Shield }

    private sealed record Column(string Header, float Width, Func<AbilityLine, Part, double, string> Text);

    private static readonly Column[] DamageColumns =
    {
        new("Casts", 44f, (l, p, _) => p == Part.Ticks ? "-" : Count(l.Casts)),
        new("Avg Cast", 96f, (l, p, _) => p switch
        {
            Part.Whole when l.Ticks > 0 => $"{Short(l.Direct / Casts(l))} ({Short(l.TickAmount / Casts(l))})",
            Part.Ticks => "-",
            Part.Hit => Short(l.Direct / Casts(l)),
            _ => Short(l.Amount / Casts(l)),
        }),
        new("Hits", 56f, (l, p, _) => p switch
        {
            Part.Whole when l.Ticks > 0 => $"{l.Hits} ({l.Ticks})",
            Part.Ticks => l.Ticks.ToString(),
            _ => l.Hits.ToString(),
        }),
        new("Avg Hit", 96f, (l, p, _) => p switch
        {
            Part.Whole when l.Ticks > 0 => $"{Short(l.Direct / Hits(l))} ({Short(l.TickAmount / l.Ticks)})",
            Part.Ticks => Short(l.TickAmount / Math.Max(1, l.Ticks)),
            _ => Short(l.Direct / Hits(l)),
        }),
        new("Crit %", 52f, (l, p, _) => p == Part.Ticks ? "-" : Pct(l.Crits, l.Hits)),
        new("DHit %", 52f, (l, p, _) => p == Part.Ticks ? "-" : Pct(l.DirectHits, l.Hits)),
        new("Uptime %", 64f, (l, p, sec) => p == Part.Hit || l.Uptime <= 0 ? "-" : $"{l.Uptime / sec * 100:N2}%"),
    };

    private static readonly Column[] HealingColumns =
    {
        new("Casts", 44f, (l, p, _) => p is Part.Ticks or Part.Shield ? "-" : Count(l.Casts)),
        new("Avg Cast", 96f, (l, p, _) => p is Part.Ticks or Part.Shield || l.Casts == 0 ? "-" : Short((p == Part.Hit ? l.Direct : l.Amount) / Casts(l))),
        new("Hits", 56f, (l, p, _) => p switch
        {
            Part.Shield => "-",
            Part.Whole when l.Ticks > 0 && l.Hits > 0 => $"{l.Hits} ({l.Ticks})",
            Part.Whole when l.Ticks > 0 => l.Ticks.ToString(),
            Part.Ticks => l.Ticks.ToString(),
            _ => Count(l.Hits),
        }),
        new("Avg Hit", 96f, (l, p, _) => p switch
        {
            Part.Shield => "-",
            Part.Ticks => Short(l.TickAmount / Math.Max(1, l.Ticks)),
            Part.Whole when l.Hits == 0 && l.Ticks > 0 => Short(l.TickAmount / l.Ticks),
            Part.Whole when l.Hits == 0 => "-",
            _ => Short(l.Direct / Hits(l)),
        }),
        new("Crit %", 52f, (l, p, _) => p is Part.Ticks or Part.Shield ? "-" : Pct(l.Crits, l.Hits)),
        new("Uptime %", 64f, (l, p, sec) => p == Part.Hit || l.Uptime <= 0 ? "-" : $"{l.Uptime / sec * 100:N2}%"),
        new("Overheal", 64f, (l, p, _) =>
        {
            if (p == Part.Shield) return "-";

            var raw = p switch { Part.Hit => l.Raw, Part.Ticks => l.TickRaw, _ => l.Raw + l.TickRaw };
            var landed = p switch { Part.Hit => l.Direct, Part.Ticks => l.TickAmount, _ => l.Amount };
            return raw > 0 && raw > landed ? $"{(1 - landed / raw) * 100:N2}%" : "-";
        }),
    };

    private static readonly Column[] TakenColumns =
    {
        new("Hits", 56f, (l, _, _) => l.Hits.ToString()),
        new("Avg Hit", 96f, (l, _, _) => Short(l.Direct / Hits(l))),
    };

    private static readonly Column[] MitigationColumns =
    {
        new("Casts", 44f, (l, _, _) => Count(l.Casts)),
        new("Hits", 56f, (l, _, _) => l.Hits.ToString()),
        new("Avg Saved", 96f, (l, _, _) => l.Hits > 0 ? Short(l.Direct / Hits(l)) : "-"),
        new("Uptime %", 68f, (l, _, sec) => l.Uptime <= 0 ? "-" : $"{l.Uptime / sec * 100:N2}%"),
    };

    private static double Casts(AbilityLine l) => Math.Max(1, l.Casts);
    private static double Hits(AbilityLine l) => Math.Max(1, l.Hits);
    private static string Count(int n) => n > 0 ? n.ToString() : "-";

    private void DrawAbilities(Snapshot snap, MeterRow row)
    {
        if (this.abilities is null)
        {
            ImGui.TextColored(Neon.Dim, snap.Title == "Overall"
                ? "Abilities are per pull. Open a single fight from the segment list."
                : this.noLog);
            return;
        }

        if (!this.abilities.IsCompleted)
        {
            ImGui.TextColored(Neon.Dim, "Reading the log...");
            return;
        }

        if (this.abilities.IsFaulted || this.abilities.IsCanceled)
        {
            ImGui.TextColored(Neon.Red, "Couldn't read the log for this fight.");
            return;
        }

        var fight = this.abilities.Result;

        if (!ReferenceEquals(this.reportedRecording, fight))
        {
            this.reportedRecording = fight;
            if (fight.Recording.Length > 0) Probe.Line($"breakdown {snap.Title}: {fight.Recording}");
        }

        if (fight.Problem is { } problem)
        {
            ImGui.TextColored(Neon.Dim, problem);
            return;
        }

        var (table, columns, rate, note) = this.view switch
        {
            View.Healing => (fight.Healing, HealingColumns, "HPS", "*Ticks and shields are estimated"),
            View.Mitigation => (fight.Mitigation, MitigationColumns, "MPS", "Damage prevented by % mitigations (multiplicative marginal split)"),
            View.Taken => (fight.Taken, TakenColumns, "DTPS", string.Empty),
            _ => (fight.Damage, DamageColumns, "DPS", "*DoT ticks are estimated"),
        };

        var name = this.Display(row.Name);
        if (!table.TryGetValue(name, out var lines) || lines.Count == 0)
        {
            ImGui.TextColored(Neon.Dim, "Nothing for this player in the log.");
            return;
        }

        var total = 0d;
        var biggest = 0d;
        foreach (var l in lines)
        {
            total += l.Amount;
            biggest = Math.Max(biggest, l.Amount);
        }

        var seconds = Math.Max(1, fight.Seconds);
        var colour = this.ColourOf(row);

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.PadOuterX;

        if (!ImGui.BeginTable($"##abilities{this.view}", columns.Length + 3, flags)) return;

        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        var ts = Chrome.TextScale;
        foreach (var c in columns) ImGui.TableSetupColumn(c.Header, ImGuiTableColumnFlags.WidthFixed, c.Width * ts);
        ImGui.TableSetupColumn(rate, ImGuiTableColumnFlags.WidthFixed, 64f * ts);
        ImGui.TableHeadersRow();

        foreach (var line in lines)
        {
            var parts = (line.Ticks > 0 ? 1 : 0) + (line.Hits > 0 ? 1 : 0) + (line.Absorbed > 0 ? 1 : 0);
            var expandable = line.Ticks > 0 || (line.Absorbed > 0 && parts > 1);
            var open = expandable && this.expanded.Contains($"{this.view}{line.Name}");

            this.AbilityRow(line.Name, line.Name, line, Part.Whole, line.Amount, total, biggest, seconds, colour, columns,
                            expandable: expandable, open: open, shieldTail: line.Absorbed, estimated: line.Absorbed > 0 && parts == 1);

            if (!open) continue;

            if (line.Ticks > 0)
                this.AbilityRow(line.Name, $"{line.Name}##tick", line, Part.Ticks, line.TickAmount, total, biggest, seconds, colour,
                                columns, indent: true, estimated: true);

            if (line.Hits > 0)
                this.AbilityRow(line.Name, $"{line.Name}##hit", line, Part.Hit, line.Direct, total, biggest, seconds, colour, columns,
                                indent: true);

            if (line.Absorbed > 0)
                this.AbilityRow(line.Name, $"{line.Name} (shield)", line, Part.Shield, line.Absorbed, total, biggest, seconds,
                                colour, columns, indent: true, estimated: true, shieldTail: line.Absorbed);
        }

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted("Total");
        ImGui.TableNextColumn();
        ImGui.TextUnformatted($"100%   {Short(total)}");
        foreach (var _ in columns) ImGui.TableNextColumn();
        ImGui.TableNextColumn();
        RightAligned($"{total / seconds:N1}");

        ImGui.EndTable();

        if (note.Length > 0)
        {
            ImGui.Spacing();
            using (Chrome.PushLabelFont())
                ImGui.TextColored(Neon.Dim, note);
        }
    }

    private void AbilityRow(string icon, string label, AbilityLine data, Part part, double amount, double total, double biggest,
                            double seconds, Vector4 colour, Column[] columns, bool expandable = false, bool open = false,
                            bool indent = false, bool estimated = false, double shieldTail = 0)
    {
        var s = Chrome.Scale;
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();

        ImGui.TableNextRow();

        ImGui.TableNextColumn();
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var x = at.X + (indent ? 18f * s : 0f);
        var shown = label.Split("##")[0];

        if (shown.Equals("attack", StringComparison.OrdinalIgnoreCase)) shown = "Auto Attack";
        shown += estimated ? "*" : string.Empty;

        var used = Abilities.Icon(dl, new Vector2(x, at.Y), line, icon);
        Chrome.TextAt(new Vector2(x + used + (used > 0 ? 6f * s : 0f), at.Y),
                      Chrome.Fit(shown, MathF.Max(20f, width - used - 24f * s)),
                      indent ? Neon.Dim : Neon.Body);

        if (expandable)
        {
            var key = $"{this.view}{label}";
            ImGui.InvisibleButton($"##expand{key}", new Vector2(width, line));
            if (ImGui.IsItemClicked() && !this.expanded.Remove(key)) this.expanded.Add(key);

            var glyph = open ? FontAwesomeIcon.CaretDown : FontAwesomeIcon.CaretRight;
            var size = Chrome.IconSize(glyph);
            Chrome.Icon(new Vector2(at.X + width - size.X, at.Y + (line - size.Y) * 0.5f), glyph, Neon.Dim);
        }
        else
        {
            ImGui.Dummy(new Vector2(width, line));
        }

        ImGui.TableNextColumn();
        {
            var cell = ImGui.GetCursorScreenPos();
            var room = ImGui.GetContentRegionAvail().X;
            var value = Short(amount);
            var pctWidth = 54f * s;
            var valueWidth = ImGui.CalcTextSize(value).X;
            var barRoom = MathF.Max(0f, room - pctWidth - valueWidth - 10f * s);
            var barLength = biggest > 0 ? barRoom * (float)(amount / biggest) : 0f;
            var barHeight = line * 0.62f;
            var barTop = cell.Y + (line - barHeight) * 0.5f;

            Chrome.TextAt(cell, total > 0 ? $"{amount / total * 100:N2}%" : "-", Neon.Dim);
            var tail = amount > 0 ? barLength * (float)(Math.Min(shieldTail, amount) / amount) : 0f;
            var lit = barLength - tail;
            var barLeft = cell.X + pctWidth;

            if (lit > 0)
                dl.AddRectFilled(new Vector2(barLeft, barTop), new Vector2(barLeft + lit, barTop + barHeight),
                                 Neon.U(estimated && tail <= 0 ? colour with { W = 0.5f } : colour), 2f * s);

            if (tail > 0)
                dl.AddRectFilled(new Vector2(barLeft + lit, barTop), new Vector2(barLeft + barLength, barTop + barHeight),
                                 Neon.U(new Vector4(colour.X * 0.45f, colour.Y * 0.45f, colour.Z * 0.45f, 1f)), 2f * s);
            Chrome.TextAt(new Vector2(cell.X + room - valueWidth, cell.Y), value, estimated ? Neon.Dim : Neon.Body);
            ImGui.Dummy(new Vector2(room, line));
        }

        foreach (var c in columns)
        {
            ImGui.TableNextColumn();
            RightAligned(c.Text(data, part, seconds));
        }

        ImGui.TableNextColumn();
        RightAligned((amount / seconds).ToString("N1"));
    }

    private static void RightAligned(string text)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var size = ImGui.CalcTextSize(text).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, width - size));
        ImGui.TextUnformatted(text);
    }

    private static string Pct(int part, int of) => of > 0 && part > 0 ? $"{part * 100.0 / of:N1}%" : "-";

    private static string Short(double v) => v switch
    {
        >= 1e6 => $"{v / 1e6:0.00}m",
        >= 1e3 => $"{v / 1e3:0.0}k",
        _ => $"{v:0}",
    };

    private Vector4 ColourOf(MeterRow row)
    {
        var teams = this.config.TeamColours;

        if (!ReferenceEquals(this.coloursFor, this.snapshot) || this.coloursTeams != teams)
        {
            this.colours.Clear();
            this.coloursFor = this.snapshot;
            this.coloursTeams = teams;
        }

        if (!this.colours.TryGetValue(row.Name, out var colour))
            this.colours[row.Name] = colour = Teams.Colour(row, this.snapshot?.TeamMode ?? 0, teams);

        return colour;
    }

    private void DrawPvpDetail(Snapshot snap)
    {
        if (snap.Scoreboard is not { Rows.Count: > 0 } board)
        {
            Chrome.BeginCard();
            Chrome.SectionLabel(string.IsNullOrEmpty(snap.Title) ? "PvP Match" : snap.Title);
            ImGui.Spacing();
            ImGui.TextColored(Neon.Dim, "End-of-match scoreboard was not captured for this match (match still in progress or exited before results).");
            if (snap.Rows.Count > 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(Neon.Dim, $"Live in-range tally: {snap.Rows.Count} players, {Format.Short(snap.TotalDamage)} total damage ({snap.Duration}).");
            }
            Chrome.EndCard();
            return;
        }

        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var dl = ImGui.GetWindowDrawList();
        var seconds = Math.Max(1.0, board.DurationSeconds);
        var isFrontline = board.TeamMode == 18;
        var teamCount = Teams.TeamCount(board.TeamMode);
        if (teamCount <= 0) teamCount = 2;

        Chrome.BeginCard();
        Chrome.SectionLabel(board.Mode);
        if (!string.IsNullOrEmpty(board.Banner))
        {
            ImGui.SameLine(0f, 12f * s);
            ImGui.TextColored(Neon.Body, board.Banner);
        }
        ImGui.SameLine(0f, 12f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, $"{board.Duration}  ·  {board.Rows.Count} players");

        ImGui.Dummy(new Vector2(0f, 6f * s));

        var innerW = Chrome.CardInnerWidth;
        var gap = 10f * s;
        var teamTileW = (innerW - gap * (teamCount - 1)) / teamCount;
        var teamTileH = 74f * s;
        var teamOrigin = ImGui.GetCursorScreenPos();

        var teamDmgTotals = new long[teamCount];
        for (var t = 0; t < teamCount; t++)
        {
            int tk = 0, td = 0, ta = 0;
            long tDmg = 0, tHeal = 0;
            var hasSelf = false;
            foreach (var r in board.Rows)
            {
                if (r.Team != t) continue;
                tk += r.Kills;
                td += r.Deaths;
                ta += r.Assists;
                tDmg += r.DamageDealt;
                tHeal += r.HpRestored;
                if (r.IsSelf) hasSelf = true;
            }
            teamDmgTotals[t] = tDmg;

            var tilePos = new Vector2(teamOrigin.X + t * (teamTileW + gap), teamOrigin.Y);
            var teamCol = Teams.TeamColour(board.TeamMode, t);
            var activeFilter = this.pvpTeamFilter == t;

            DrawHeroTile(dl, tilePos, teamTileW, teamTileH, teamCol,
                         Teams.TeamName(board.TeamMode, t),
                         $"{tk}K / {td}D / {ta}A",
                         activeFilter ? teamCol : Neon.Body,
                         $"{Format.Short(tDmg)} dmg  ·  {Format.Short(tHeal)} heal",
                         badge: hasSelf ? "YOUR TEAM" : null,
                         badgeCol: Neon.Accent);

            if (activeFilter)
            {
                dl.AddRect(tilePos, tilePos + new Vector2(teamTileW, teamTileH),
                           Neon.U(teamCol with { W = 0.85f }), 8f * s, ImDrawFlags.None, MathF.Max(1.5f, 1.5f * s));
            }

            ImGui.SetCursorScreenPos(tilePos);
            if (ImGui.InvisibleButton($"##pvp_team_card_{t}", new Vector2(teamTileW, teamTileH)))
                this.pvpTeamFilter = this.pvpTeamFilter == t ? -1 : t;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(activeFilter ? "Click to show all teams" : $"Click to filter scoreboard to {Teams.TeamName(board.TeamMode, t)}");
        }
        ImGui.SetCursorScreenPos(new Vector2(teamOrigin.X, teamOrigin.Y + teamTileH));
        ImGui.Dummy(Vector2.Zero);
        Chrome.EndCard();

        var selected = board.Rows.Find(r => r.Name == this.who)
                    ?? board.Rows.Find(r => r.IsSelf)
                    ?? board.Rows[0];
        var selGrade = PvpGrades.Evaluate(selected, board.TeamMode, board.DurationSeconds);

        Chrome.BeginCard();
        var spotHeader = selected.Name;
        if (!string.IsNullOrEmpty(selected.World)) spotHeader += $"  ·  {selected.World}";
        if (!string.IsNullOrEmpty(selected.Alliance)) spotHeader += $"  ·  Alliance {selected.Alliance}";
        Chrome.SectionLabel("Player Spotlight");
        ImGui.SameLine(0f, 12f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Teams.TeamColour(board.TeamMode, selected.Team), spotHeader);

        if (selected.IsSelf && PersonalBests.GetPvp(board.Mode, board.Zone, selected.Job) is { } pvpPb)
        {
            var hitPb = selected.DamageDealt >= pvpPb.BestDamage
                     || selected.Kills >= pvpPb.BestKills
                     || selGrade.Score >= pvpPb.BestGradeScore - 0.001;
            ImGui.SameLine(0f, 12f * s);
            using (Chrome.PushLabelFont())
            {
                var pbCol = hitPb ? new Vector4(1.00f, 0.82f, 0.25f, 1f) : Neon.Dim;
                var pbText = $"Map PB ({selected.Job}): {Format.Short(pvpPb.BestDamage)} dmg · {pvpPb.BestKills}K · {pvpPb.BestGradeLetter} ({pvpPb.Matches} matches)";
                ImGui.TextColored(pbCol, hitPb ? $"PB!  {pbText}" : pbText);
            }
        }

        ImGui.Dummy(new Vector2(0f, 6f * s));

        var spotH = 74f * s;
        var emblemW = 92f * s;
        var spotW = (Chrome.CardInnerWidth - emblemW - gap * 4f) / 4f;
        var spotOrigin = ImGui.GetCursorScreenPos();
        var spotCol = this.config.TeamColours
            ? Teams.TeamColour(board.TeamMode, selected.Team)
            : JobColours.For(selected.Job, selected.Name);

        DrawPvpGradeEmblem(dl, spotOrigin, emblemW, spotH, selGrade);
        if (ImGui.IsMouseHoveringRect(spotOrigin, spotOrigin + new Vector2(emblemW, spotH)))
            ImGui.SetTooltip(selGrade.Tooltip);

        var tilesX = spotOrigin.X + emblemW + gap;
        var kda = (selected.Kills + selected.Assists) / Math.Max(1.0, selected.Deaths);
        DrawHeroTile(dl, new Vector2(tilesX, spotOrigin.Y), spotW, spotH, spotCol,
                     "K / D / A", $"{selected.Kills} / {selected.Deaths} / {selected.Assists}", Neon.Body,
                     $"KDA {kda:0.00}  ·  {selected.Job}");

        var teamDmg = selected.Team >= 0 && selected.Team < teamDmgTotals.Length ? teamDmgTotals[selected.Team] : 0L;
        var teamShare = teamDmg > 0 ? selected.DamageDealt * 100.0 / teamDmg : 0.0;
        DrawHeroTile(dl, new Vector2(tilesX + (spotW + gap), spotOrigin.Y), spotW, spotH, Neon.Accent,
                     "Damage Dealt", Format.Short(selected.DamageDealt), Neon.Accent,
                     $"{Format.Short(selected.DamageDealt / seconds)}/s  ·  {teamShare:0.0}% team");

        DrawHeroTile(dl, new Vector2(tilesX + (spotW + gap) * 2f, spotOrigin.Y), spotW, spotH, Neon.Green,
                     "HP Restored", Format.Short(selected.HpRestored), Neon.Green,
                     $"{Format.Short(selected.HpRestored / seconds)}/s");

        var isWorqor = isFrontline && board.Zone.Contains("Worqor", StringComparison.OrdinalIgnoreCase);
        var isShatter = isFrontline && board.Zone.Contains("Shatter", StringComparison.OrdinalIgnoreCase);
        var objHeader = !isFrontline ? "Crystal"
                      : isWorqor ? "Claim"
                      : isShatter ? "Obj"
                      : "Claims";
        var showObjCol = !isFrontline || board.Rows.Exists(r => r.ObjectiveValue > 0);

        string FormatObj(PvpScoreboardRow r)
        {
            if (!isFrontline) return string.IsNullOrEmpty(r.ObjectiveText) ? "-" : r.ObjectiveText;
            if (r.ObjectiveValue <= 0) return "-";
            if (isWorqor) return $"{r.ObjectiveValue / 60}:{r.ObjectiveValue % 60:00}";
            return r.ObjectiveValue.ToString("N0");
        }

        var objSub = showObjCol
            ? $"{objHeader} {FormatObj(selected)}"
            : $"{Format.Short(selected.DamageTaken / seconds)}/s taken";
        DrawHeroTile(dl, new Vector2(tilesX + (spotW + gap) * 3f, spotOrigin.Y), spotW, spotH, Neon.Amber,
                     "Damage Taken", Format.Short(selected.DamageTaken), Neon.Body,
                     objSub);

        ImGui.Dummy(new Vector2(0f, spotH));
        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Match Scoreboard");

        ImGui.SameLine(0f, 16f * s);
        this.DrawPvpFilterPill("All", -1, Neon.Accent);
        for (var t = 0; t < teamCount; t++)
        {
            ImGui.SameLine(0f, 6f * s);
            this.DrawPvpFilterPill(Teams.TeamName(board.TeamMode, t), t, Teams.TeamColour(board.TeamMode, t));
        }

        ImGui.Dummy(new Vector2(0f, 6f * s));

        var filtered = new List<PvpScoreboardRow>(board.Rows.Count);
        long maxDmg = 1;
        foreach (var r in board.Rows)
        {
            if (this.pvpTeamFilter >= 0 && r.Team != this.pvpTeamFilter) continue;
            filtered.Add(r);
            if (r.DamageDealt > maxDmg) maxDmg = r.DamageDealt;
        }

        var grades = new Dictionary<string, PvpGradeResult>(filtered.Count, StringComparer.Ordinal);
        foreach (var r in filtered)
            grades[r.Name] = PvpGrades.Evaluate(r, board.TeamMode, board.DurationSeconds);

        filtered.Sort((a, b) =>
        {
            var cmp = this.pvpSort switch
            {
                PvpSort.Name => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                PvpSort.Grade => grades[a.Name].Score.CompareTo(grades[b.Name].Score),
                PvpSort.Kills => a.Kills.CompareTo(b.Kills),
                PvpSort.Deaths => a.Deaths.CompareTo(b.Deaths),
                PvpSort.Assists => a.Assists.CompareTo(b.Assists),
                PvpSort.Taken => a.DamageTaken.CompareTo(b.DamageTaken),
                PvpSort.Healed => a.HpRestored.CompareTo(b.HpRestored),
                PvpSort.Objective => isFrontline
                    ? a.ObjectiveValue.CompareTo(b.ObjectiveValue)
                    : ParseCrystalSeconds(a.ObjectiveText).CompareTo(ParseCrystalSeconds(b.ObjectiveText)),
                _ => a.DamageDealt.CompareTo(b.DamageDealt),
            };
            if (cmp == 0) cmp = a.DamageDealt.CompareTo(b.DamageDealt);
            return this.pvpSortAsc ? cmp : -cmp;
        });

        var tableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                       | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX
                       | ImGuiTableFlags.NoSavedSettings;

        var colCount = showObjCol ? 10 : 9;
        if (ImGui.BeginTable("##pvp_scoreboard", colCount, tableFlags, new Vector2(Chrome.CardInnerWidth, 0f)))
        {
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 28f * ts);
            ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("Grade", ImGuiTableColumnFlags.WidthFixed, 46f * ts);
            ImGui.TableSetupColumn("K", ImGuiTableColumnFlags.WidthFixed, 34f * ts);
            ImGui.TableSetupColumn("D", ImGuiTableColumnFlags.WidthFixed, 34f * ts);
            ImGui.TableSetupColumn("A", ImGuiTableColumnFlags.WidthFixed, 34f * ts);
            ImGui.TableSetupColumn("Damage", ImGuiTableColumnFlags.WidthStretch, 1.0f);
            ImGui.TableSetupColumn("Taken", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("Healed", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            if (showObjCol)
                ImGui.TableSetupColumn(objHeader, ImGuiTableColumnFlags.WidthFixed, 68f * ts);

            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            ImGui.TableSetColumnIndex(0);
            ImGui.TextColored(Neon.Dim, "#");
            ImGui.TableSetColumnIndex(1);
            this.PvpSortHeader("Player", PvpSort.Name, rightAlign: false);
            ImGui.TableSetColumnIndex(2);
            this.PvpSortHeader("Grade", PvpSort.Grade, rightAlign: true);
            ImGui.TableSetColumnIndex(3);
            this.PvpSortHeader("K", PvpSort.Kills, rightAlign: true);
            ImGui.TableSetColumnIndex(4);
            this.PvpSortHeader("D", PvpSort.Deaths, rightAlign: true);
            ImGui.TableSetColumnIndex(5);
            this.PvpSortHeader("A", PvpSort.Assists, rightAlign: true);
            ImGui.TableSetColumnIndex(6);
            this.PvpSortHeader("Damage", PvpSort.Damage, rightAlign: true);
            ImGui.TableSetColumnIndex(7);
            this.PvpSortHeader("Taken", PvpSort.Taken, rightAlign: true);
            ImGui.TableSetColumnIndex(8);
            this.PvpSortHeader("Healed", PvpSort.Healed, rightAlign: true);
            if (showObjCol)
            {
                ImGui.TableSetColumnIndex(9);
                this.PvpSortHeader(objHeader, PvpSort.Objective, rightAlign: true);
            }

            var lineH = ImGui.GetTextLineHeight();
            var iconSz = lineH;

            for (var i = 0; i < filtered.Count; i++)
            {
                var r = filtered[i];
                var isSelected = r.Name == selected.Name;
                var teamCol = Teams.TeamColour(board.TeamMode, r.Team);
                var barCol = this.config.TeamColours ? teamCol : JobColours.For(r.Job, r.Name);

                ImGui.TableNextRow();
                if (r.IsSelf)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Neon.U(Neon.Accent with { W = 0.14f }));
                else if (isSelected)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Neon.U(Neon.WellHover));

                ImGui.TableSetColumnIndex(0);
                ImGui.TextColored(Neon.Dim, $"{i + 1}");

                ImGui.TableSetColumnIndex(1);
                var cellPos = ImGui.GetCursorScreenPos();
                var cellW = ImGui.GetContentRegionAvail().X;
                dl.AddRectFilled(
                    new Vector2(cellPos.X, cellPos.Y + 2f * s),
                    new Vector2(cellPos.X + MathF.Max(3f, 3f * s), cellPos.Y + lineH - 2f * s),
                    Neon.U(teamCol), 1.5f * s);
                var cursorX = cellPos.X + 7f * s;
                if (isFrontline && !string.IsNullOrEmpty(r.Alliance))
                {
                    using (Chrome.PushLabelFont())
                    {
                        var alH = ImGui.GetTextLineHeight();
                        Chrome.TextAt(new Vector2(cursorX, cellPos.Y + (lineH - alH) * 0.5f), r.Alliance, Neon.Dim);
                    }
                    cursorX += 14f * ts;
                }
                JobIcons.Draw(r.Job, new Vector2(cursorX, cellPos.Y), iconSz);

                var nameX = cursorX + iconSz + 6f * s;
                var nameCol = r.IsSelf ? Neon.Accent : isSelected ? Neon.Body : Neon.Body;
                var pvpName = DiscordExport.DisplayName(r.Name, r.Job, r.IsSelf, this.localName(), this.config.AnonymizeNames);
                var nameText = Chrome.Fit(pvpName, MathF.Max(40f, cellW - (nameX - cellPos.X) - 70f * ts));
                Chrome.TextAt(new Vector2(nameX, cellPos.Y), nameText, nameCol);

                if (!string.IsNullOrEmpty(r.World) && (!this.config.AnonymizeNames || r.IsSelf))
                {
                    var nameW = ImGui.CalcTextSize(nameText).X;
                    using (Chrome.PushLabelFont())
                    {
                        var worldAvail = cellPos.X + cellW - (nameX + nameW + 6f * s);
                        if (worldAvail > 28f * ts)
                        {
                            var worldText = Chrome.Fit(r.World, worldAvail);
                            Chrome.TextAt(new Vector2(nameX + nameW + 6f * s, cellPos.Y + (lineH - ImGui.GetTextLineHeight()) * 0.5f),
                                          worldText, Neon.Dim);
                        }
                    }
                }

                if (ImGui.InvisibleButton($"##pvp_row_{i}_{r.Name}", new Vector2(MathF.Max(20f, cellW), lineH)))
                    this.who = r.Name;

                var g = grades[r.Name];
                ImGui.TableSetColumnIndex(2);
                var gPos = ImGui.GetCursorScreenPos();
                var gAvail = ImGui.GetContentRegionAvail().X;
                var gTextW = ImGui.CalcTextSize(g.Letter).X;
                var gIsS = g.Letter is "S" or "S+";
                if (gIsS)
                {
                    var pulse = 0.78f + 0.22f * MathF.Sin((float)ImGui.GetTime() * (g.Letter == "S+" ? 4.2f : 2.6f));
                    var pillW = MathF.Max(gTextW + 10f * s, 28f * ts);
                    var pillMin = new Vector2(gPos.X + MathF.Max(0f, gAvail - pillW), gPos.Y);
                    var pillMax = new Vector2(pillMin.X + pillW, gPos.Y + lineH);
                    dl.AddRectFilled(pillMin, pillMax, Neon.U(g.Colour with { W = (g.Letter == "S+" ? 0.22f : 0.14f) * pulse }), 4f * s);
                    dl.AddRect(pillMin, pillMax, Neon.U(g.Colour with { W = (g.Letter == "S+" ? 0.85f : 0.55f) * pulse }), 4f * s, ImDrawFlags.None, MathF.Max(1f, s));
                    var tx = pillMin.X + (pillW - gTextW) * 0.5f;
                    Chrome.TextAt(new Vector2(tx + 1f, gPos.Y + 1f), g.Letter, new Vector4(0f, 0f, 0f, 0.75f));
                    Chrome.TextAt(new Vector2(tx, gPos.Y), g.Letter, g.Colour);
                    ImGui.Dummy(new Vector2(gAvail, lineH));
                }
                else
                {
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, gAvail - gTextW));
                    ImGui.TextColored(g.Colour, g.Letter);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(g.Tooltip);

                ImGui.TableSetColumnIndex(3);
                RightAligned(r.Kills.ToString());
                ImGui.TableSetColumnIndex(4);
                RightAligned(r.Deaths.ToString());
                ImGui.TableSetColumnIndex(5);
                RightAligned(r.Assists.ToString());

                ImGui.TableSetColumnIndex(6);
                var dmgPos = ImGui.GetCursorScreenPos();
                var dmgRoom = ImGui.GetContentRegionAvail().X;
                var dmgText = Format.Short(r.DamageDealt);
                var dmgTextW = ImGui.CalcTextSize(dmgText).X;
                var barAvail = MathF.Max(0f, dmgRoom - dmgTextW - 10f * s);
                var barLen = maxDmg > 0 ? barAvail * (float)(r.DamageDealt / (double)maxDmg) : 0f;
                if (barLen > 1f)
                {
                    var barH = MathF.Max(6f, lineH * 0.52f);
                    var barTop = dmgPos.Y + (lineH - barH) * 0.5f;
                    dl.AddRectFilled(new Vector2(dmgPos.X, barTop), new Vector2(dmgPos.X + barLen, barTop + barH),
                                     Neon.U(barCol with { W = 0.85f }), 2f * s);
                }
                Chrome.TextAt(new Vector2(dmgPos.X + dmgRoom - dmgTextW, dmgPos.Y), dmgText, Neon.Body);
                ImGui.Dummy(new Vector2(dmgRoom, lineH));

                ImGui.TableSetColumnIndex(7);
                RightAligned(Format.Short(r.DamageTaken));
                ImGui.TableSetColumnIndex(8);
                RightAligned(Format.Short(r.HpRestored));
                if (showObjCol)
                {
                    ImGui.TableSetColumnIndex(9);
                    RightAligned(FormatObj(r));
                }
            }

            ImGui.EndTable();
        }

        Chrome.EndCard();
    }

    private void DrawPvpFilterPill(string label, int teamValue, Vector4 colour)
    {
        var s = Chrome.Scale;
        var active = this.pvpTeamFilter == teamValue;
        using (Chrome.PushLabelFont())
        {
            var textSize = ImGui.CalcTextSize(label);
            var pillSize = new Vector2(textSize.X + 16f * s, textSize.Y + 6f * s);
            var pos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();

            var clicked = ImGui.InvisibleButton($"##pvp_filter_{teamValue}", pillSize);
            var hovered = ImGui.IsItemHovered();

            var bg = active ? colour with { W = 0.22f } : hovered ? Neon.WellHover : Neon.Well;
            var border = active ? colour with { W = 0.80f } : Neon.Edge;
            dl.AddRectFilled(pos, pos + pillSize, Neon.U(bg), 6f * s);
            dl.AddRect(pos, pos + pillSize, Neon.U(border), 6f * s, ImDrawFlags.None, MathF.Max(1f, s));
            Chrome.TextAt(pos + new Vector2(8f * s, 3f * s), label, active ? colour : hovered ? Neon.Body : Neon.Dim);

            if (clicked) this.pvpTeamFilter = teamValue;
        }
    }

    private void PvpSortHeader(string label, PvpSort column, bool rightAlign)
    {
        var active = this.pvpSort == column;
        var text = active ? (this.pvpSortAsc ? $"{label} ^" : $"{label} v") : label;
        var avail = ImGui.GetContentRegionAvail().X;
        var size = ImGui.CalcTextSize(text);

        if (rightAlign && avail > size.X)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - size.X);

        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton($"##pvp_hdr_{column}", new Vector2(MathF.Max(size.X, 16f), size.Y)))
        {
            if (this.pvpSort == column)
                this.pvpSortAsc = !this.pvpSortAsc;
            else
            {
                this.pvpSort = column;
                this.pvpSortAsc = column == PvpSort.Name;
            }
        }
        var hovered = ImGui.IsItemHovered();
        Chrome.TextAt(pos, text, active ? Neon.Accent : hovered ? Neon.Body : Neon.Dim);
    }

    private static void DrawPvpGradeEmblem(ImDrawListPtr dl, Vector2 min, float w, float h, PvpGradeResult grade)
    {
        var s = Chrome.Scale;
        var max = new Vector2(min.X + w, min.Y + h);
        var center = new Vector2(min.X + w * 0.5f, min.Y + h * 0.5f);
        var rounding = 8f * s;
        var col = grade.Colour;
        var isSPlus = grade.Letter == "S+";
        var isS = grade.Letter == "S";
        var t = (float)ImGui.GetTime();

        if (isSPlus || isS)
        {
            var pulse = 0.65f + 0.35f * MathF.Sin(t * (isSPlus ? 4.0f : 2.5f));
            var spread = (isSPlus ? 4.5f : 2.5f) * s;
            dl.AddRectFilled(
                new Vector2(min.X - spread, min.Y - spread),
                new Vector2(max.X + spread, max.Y + spread),
                Neon.U(col with { W = (isSPlus ? 0.16f : 0.09f) * pulse }),
                rounding + spread);
        }

        dl.AddRectFilled(min, max, Neon.U(Neon.Bezel), rounding);

        dl.PushClipRect(min, max, true);
        if (isSPlus || isS)
        {
            var pulse = 0.72f + 0.28f * MathF.Sin(t * (isSPlus ? 3.8f : 2.2f));
            var topGlow = Neon.U(col with { W = (isSPlus ? 0.28f : 0.18f) * pulse });
            var botGlow = Neon.U(col with { W = isSPlus ? 0.06f : 0.03f });
            dl.AddRectFilledMultiColor(min, max, topGlow, topGlow, botGlow, botGlow);

            var cycle = isSPlus ? 2.4f : 3.6f;
            var phase = (t % cycle) / cycle;
            if (phase < 0.55f)
            {
                var p = phase / 0.55f;
                var sweepX = min.X - w * 0.6f + (w * 2.2f) * p;
                var band = (isSPlus ? 18f : 12f) * s;
                var skew = 26f * s;
                var sheenAlpha = (isSPlus ? 0.26f : 0.14f) * MathF.Sin(p * MathF.PI);
                var sheenCol = Neon.U(new Vector4(1f, 0.97f, 0.85f, sheenAlpha));
                dl.AddQuadFilled(
                    new Vector2(sweepX, min.Y),
                    new Vector2(sweepX + band, min.Y),
                    new Vector2(sweepX + band - skew, max.Y),
                    new Vector2(sweepX - skew, max.Y),
                    sheenCol);
            }

            if (isSPlus)
            {
                DrawStarGlint(dl, new Vector2(min.X + 14f * s, min.Y + 16f * s), 5.5f * s,
                              0.45f + 0.55f * MathF.Sin(t * 5.2f), col);
                DrawStarGlint(dl, new Vector2(max.X - 13f * s, min.Y + 22f * s), 4.5f * s,
                              0.45f + 0.55f * MathF.Sin(t * 5.2f + 2.1f), col);
                DrawStarGlint(dl, new Vector2(max.X - 16f * s, max.Y - 16f * s), 4.0f * s,
                              0.45f + 0.55f * MathF.Sin(t * 5.2f + 4.2f), col);
            }
        }
        else
        {

            dl.AddRectFilled(min, new Vector2(max.X, min.Y + MathF.Max(2f, 2f * s)), Neon.U(col with { W = 0.75f }));
        }
        dl.PopClipRect();

        if (isSPlus || isS)
        {
            var pulse = 0.75f + 0.25f * MathF.Sin(t * (isSPlus ? 4.0f : 2.5f));
            dl.AddRect(min, max, Neon.U(col with { W = (isSPlus ? 0.95f : 0.75f) * pulse }),
                       rounding, ImDrawFlags.None, MathF.Max(1.5f, (isSPlus ? 2.0f : 1.5f) * s));
            if (isSPlus)
            {
                var inset = 3f * s;
                dl.AddRect(new Vector2(min.X + inset, min.Y + inset),
                           new Vector2(max.X - inset, max.Y - inset),
                           Neon.U(new Vector4(1f, 0.95f, 0.75f, 0.35f * pulse)),
                           MathF.Max(2f, rounding - inset), ImDrawFlags.None, MathF.Max(1f, s));
            }
        }
        else
        {
            dl.AddRect(min, max, Neon.U(Neon.Edge), rounding, ImDrawFlags.None, MathF.Max(1f, s));
        }

        var font = ImGui.GetFont();
        var baseSize = MathF.Max(1f, ImGui.GetFontSize());
        var bigSize = (isSPlus ? 34f : isS ? 32f : 28f) * Chrome.TextScale;
        var letterSz = ImGui.CalcTextSize(grade.Letter) * (bigSize / baseSize);
        var letterPos = new Vector2(center.X - letterSz.X * 0.5f, min.Y + (h - 14f * s - letterSz.Y) * 0.5f + 2f * s);

        if (isSPlus || isS)
        {
            dl.AddText(font, bigSize, letterPos + new Vector2(0f, 0f), Neon.U(col with { W = 0.30f }), grade.Letter);
            dl.AddText(font, bigSize, letterPos + new Vector2(2f * s, 2f * s), Neon.U(new Vector4(0f, 0f, 0f, 0.85f)), grade.Letter);
        }
        else
        {
            dl.AddText(font, bigSize, letterPos + new Vector2(1.5f * s, 1.5f * s), Neon.U(new Vector4(0f, 0f, 0f, 0.70f)), grade.Letter);
        }
        dl.AddText(font, bigSize, letterPos, Neon.U(isSPlus ? new Vector4(1f, 0.93f, 0.55f, 1f) : col), grade.Letter);

        using (Chrome.PushLabelFont())
        {
            var sub = $"{grade.Score:0.00}x";
            var subSz = ImGui.CalcTextSize(sub);
            Chrome.TextAt(new Vector2(center.X - subSz.X * 0.5f, max.Y - subSz.Y - 6f * s),
                          sub, isSPlus ? col : Neon.Dim);
        }
    }

    private static void DrawStarGlint(ImDrawListPtr dl, Vector2 c, float r, float alpha, Vector4 col)
    {
        if (alpha <= 0.05f) return;
        var inner = r * 0.24f;
        var cBright = Neon.U(new Vector4(1f, 0.98f, 0.85f, alpha));
        var cSoft = Neon.U(col with { W = alpha * 0.55f });

        dl.AddQuadFilled(
            new Vector2(c.X, c.Y - r),
            new Vector2(c.X + inner, c.Y),
            new Vector2(c.X, c.Y + r),
            new Vector2(c.X - inner, c.Y),
            cBright);
        dl.AddQuadFilled(
            new Vector2(c.X - r, c.Y),
            new Vector2(c.X, c.Y + inner),
            new Vector2(c.X + r, c.Y),
            new Vector2(c.X, c.Y - inner),
            cBright);
        dl.AddCircleFilled(c, inner * 1.4f, cSoft);
    }

    private static int ParseCrystalSeconds(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var parts = text.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s)
            ? m * 60 + s
            : 0;
    }

    private void DrawHistoryView()
    {
        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var dl = ImGui.GetWindowDrawList();
        var recent = this.history.Recent();

        var totalSec = 0;
        var pveCount = 0;
        var pvpCount = 0;
        var filtered = new List<Snapshot>(recent.Count);
        foreach (var seg in recent)
        {
            if (this.config.HideShortPulls && seg.DurationSeconds < 10) continue;
            var pvp = IsPvp(seg);
            if (pvp) pvpCount++; else pveCount++;
            totalSec += seg.DurationSeconds;
            if (this.historyFilter == 1 && pvp) continue;
            if (this.historyFilter == 2 && !pvp) continue;
            filtered.Add(seg);
        }

        Chrome.BeginCard();
        Chrome.SectionLabel("Session Overview");
        ImGui.SameLine(0f, 14f * s);
        var span = TimeSpan.FromSeconds(totalSec);
        var timeStr = span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes:00}m" : $"{(int)span.TotalMinutes}m {span.Seconds:00}s";
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, $"{recent.Count} pull(s)  ·  {pveCount} PvE  ·  {pvpCount} PvP  ·  {timeStr} total combat");

        ImGui.Dummy(new Vector2(0f, 6f * s));
        this.DrawHistoryFilterPill("All", 0);
        ImGui.SameLine(0f, 6f * s);
        this.DrawHistoryFilterPill($"PvE ({pveCount})", 1);
        ImGui.SameLine(0f, 6f * s);
        this.DrawHistoryFilterPill($"PvP ({pvpCount})", 2);

        if (this.histLogs is null || (DateTime.UtcNow - this.histLogsAt).TotalSeconds > 10)
        {
            this.histLogs = LogImporter.ListLogs();
            this.histLogsAt = DateTime.UtcNow;
            if (this.histSelectedLog >= this.histLogs.Count)
                this.histSelectedLog = Math.Max(0, this.histLogs.Count - 1);
        }

        if (this.histLogs.Count > 0)
        {
            ImGui.SameLine(0f, 18f * s);
            var chosen = this.histLogs[this.histSelectedLog];
            var preview = $"{chosen.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {chosen.SizeBytes / (1024.0 * 1024.0):0.1} MB{(chosen.IsActive ? " (Active)" : "")}";
            ImGui.SetNextItemWidth(250f * s);
            if (ImGui.BeginCombo("##dm_hist_log_pick", preview))
            {
                for (var i = 0; i < this.histLogs.Count; i++)
                {
                    var l = this.histLogs[i];
                    var label = $"{l.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {l.SizeBytes / (1024.0 * 1024.0):0.1} MB{(l.IsActive ? " (Active)" : "")}##hlog_{i}";
                    if (ImGui.Selectable(label, i == this.histSelectedLog))
                        this.histSelectedLog = i;
                }
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, 8f * s);
            if (Chrome.NeonButton(this.histImporting ? "Loading...##dm_hist_load" : "Load Fights##dm_hist_load",
                                  Neon.Accent, primary: true, disabled: this.histImporting))
            {
                this.histImporting = true;
                this.histImportStatus = "Scanning log...";
                var path = chosen.FullPath;
                var me = this.localName();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var found = await LogImporter.ImportAsync(path, me).ConfigureAwait(false);
                        var added = this.history.Import(found);
                        this.histImportStatus = found.Count == 0
                            ? "No combat encounters found."
                            : added == 0
                                ? $"All {found.Count} fight(s) already loaded."
                                : $"Loaded {added} fight(s).";
                    }
                    catch (Exception ex)
                    {
                        this.histImportStatus = $"Import failed: {ex.Message}";
                    }
                    finally
                    {
                        this.histImporting = false;
                    }
                });
            }

            if (!string.IsNullOrEmpty(this.histImportStatus))
            {
                ImGui.SameLine(0f, 10f * s);
                using (Chrome.PushLabelFont())
                    ImGui.TextColored(Neon.Green, this.histImportStatus);
            }
        }
        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Pulls");
        ImGui.SameLine(0f, 12f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Click any encounter to open its full breakdown");
        ImGui.Dummy(new Vector2(0f, 6f * s));

        if (filtered.Count == 0)
        {
            ImGui.TextColored(Neon.Dim, "No encounters match this filter yet. Fight something or import a past log in Settings -> General.");
            Chrome.EndCard();
            return;
        }

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                  | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX
                  | ImGuiTableFlags.NoSavedSettings;

        if (ImGui.BeginTable("##dm_pull_history", 8, flags, new Vector2(Chrome.CardInnerWidth, 0f)))
        {
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 30f * ts);
            ImGui.TableSetupColumn("Encounter", ImGuiTableColumnFlags.WidthStretch, 1.8f);
            ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 86f * ts);
            ImGui.TableSetupColumn("Length", ImGuiTableColumnFlags.WidthFixed, 58f * ts);
            ImGui.TableSetupColumn("Raid DPS", ImGuiTableColumnFlags.WidthFixed, 86f * ts);
            ImGui.TableSetupColumn("Total Dmg", ImGuiTableColumnFlags.WidthFixed, 84f * ts);
            ImGui.TableSetupColumn("Deaths", ImGuiTableColumnFlags.WidthFixed, 56f * ts);
            ImGui.TableHeadersRow();

            var lineH = ImGui.GetTextLineHeight();
            var today = DateTime.Today;

            for (var i = 0; i < filtered.Count; i++)
            {
                var seg = filtered[i];
                var pullNum = filtered.Count - i;
                var isCurrent = ReferenceEquals(seg, this.snapshot);
                var pvp = IsPvp(seg);

                var deaths = 0;
                foreach (var r in seg.Rows)
                    if (!IinactLink.IsNpc(r)) deaths += r.Deaths;

                ImGui.TableNextRow();
                if (isCurrent)
                    ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, Neon.U(Neon.Accent with { W = 0.14f }));

                ImGui.TableSetColumnIndex(0);
                ImGui.TextColored(Neon.Dim, $"{pullNum}");

                ImGui.TableSetColumnIndex(1);
                var cellPos = ImGui.GetCursorScreenPos();
                var cellW = ImGui.GetContentRegionAvail().X;
                var title = string.IsNullOrEmpty(seg.Title) ? "Encounter" : seg.Title;

                var badgeText = pvp ? "PVP" : seg.Imported ? "LOG" : null;
                var badgeCol = pvp ? Neon.Amber : Neon.Accent;
                var cursorX = cellPos.X;
                if (badgeText is not null)
                {
                    using (Chrome.PushLabelFont())
                    {
                        var bSz = ImGui.CalcTextSize(badgeText);
                        var bW = bSz.X + 8f * s;
                        var bH = bSz.Y + 2f * s;
                        var bY = cellPos.Y + (lineH - bH) * 0.5f;
                        dl.AddRectFilled(new Vector2(cursorX, bY), new Vector2(cursorX + bW, bY + bH),
                                         Neon.U(badgeCol with { W = 0.18f }), 4f * s);
                        Chrome.TextAt(new Vector2(cursorX + 4f * s, bY + 1f * s), badgeText, badgeCol);
                        cursorX += bW + 6f * s;
                    }
                }

                var titleFit = Chrome.Fit(title, MathF.Max(60f, cellW - (cursorX - cellPos.X) - 90f * ts));
                Chrome.TextAt(new Vector2(cursorX, cellPos.Y), titleFit, isCurrent ? Neon.Accent : Neon.Body);

                if (!string.IsNullOrEmpty(seg.Zone))
                {
                    var titleW = ImGui.CalcTextSize(titleFit).X;
                    using (Chrome.PushLabelFont())
                    {
                        var zoneAvail = cellPos.X + cellW - (cursorX + titleW + 8f * s);
                        if (zoneAvail > 36f * ts)
                        {
                            var zText = Chrome.Fit(seg.Zone, zoneAvail);
                            Chrome.TextAt(new Vector2(cursorX + titleW + 8f * s, cellPos.Y + (lineH - ImGui.GetTextLineHeight()) * 0.5f),
                                          zText, Neon.Dim);
                        }
                    }
                }

                if (ImGui.InvisibleButton($"##hist_row_{i}", new Vector2(MathF.Max(20f, cellW), lineH)))
                {
                    var pick = seg.Rows.Find(r => r.IsSelf)?.Name
                            ?? seg.Rows.Find(r => !IinactLink.IsNpc(r))?.Name
                            ?? string.Empty;
                    this.Show(seg, pick);
                }

                ImGui.TableSetColumnIndex(2);
                if (pvp)
                {
                    RightAligned("-");
                }
                else if (seg.Killed)
                {
                    var kText = "Kill";
                    var kW = ImGui.CalcTextSize(kText).X;
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - kW));
                    ImGui.TextColored(Neon.Green, kText);
                }
                else if (seg.BossHpPct >= 0f)
                {
                    var wText = $"{seg.BossHpPct:0.0}%";
                    var wW = ImGui.CalcTextSize(wText).X;
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - wW));
                    ImGui.TextColored(seg.BossHpPct <= 15f ? Neon.Amber : Neon.Red, wText);
                }
                else
                {
                    RightAligned("-");
                }

                ImGui.TableSetColumnIndex(3);
                var timeLabel = seg.StartedAt.Date == today
                    ? seg.StartedAt.ToString("HH:mm")
                    : seg.StartedAt.ToString("MM/dd HH:mm");
                RightAligned(timeLabel);

                ImGui.TableSetColumnIndex(4);
                RightAligned(seg.Duration);

                ImGui.TableSetColumnIndex(5);
                RightAligned(Format.Short(seg.RaidDps));

                ImGui.TableSetColumnIndex(6);
                RightAligned(Format.Short(seg.TotalDamage));

                ImGui.TableSetColumnIndex(7);
                var dText = deaths.ToString();
                var dW = ImGui.CalcTextSize(dText).X;
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - dW));
                ImGui.TextColored(deaths == 0 ? Neon.Green : Neon.Red, dText);
            }

            ImGui.EndTable();
        }

        Chrome.EndCard();
    }

    private void DrawHistoryFilterPill(string label, int value)
    {
        var s = Chrome.Scale;
        var active = this.historyFilter == value;
        using (Chrome.PushLabelFont())
        {
            var textSize = ImGui.CalcTextSize(label);
            var pillSize = new Vector2(textSize.X + 16f * s, textSize.Y + 6f * s);
            var pos = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();

            var clicked = ImGui.InvisibleButton($"##hist_flt_{value}", pillSize);
            var hovered = ImGui.IsItemHovered();

            var bg = active ? Neon.Accent with { W = 0.22f } : hovered ? Neon.WellHover : Neon.Well;
            var border = active ? Neon.Accent with { W = 0.80f } : Neon.Edge;
            dl.AddRectFilled(pos, pos + pillSize, Neon.U(bg), 6f * s);
            dl.AddRect(pos, pos + pillSize, Neon.U(border), 6f * s, ImDrawFlags.None, MathF.Max(1f, s));
            Chrome.TextAt(pos + new Vector2(8f * s, 3f * s), label, active ? Neon.Accent : hovered ? Neon.Body : Neon.Dim);

            if (clicked) this.historyFilter = value;
        }
    }

    private void DrawTimelineCard(Snapshot snap, MeterRow row)
    {
        if (this.abilities is not { IsCompletedSuccessfully: true } t || t.Result.Problem is not null) return;
        var fight = t.Result;
        var raid = fight.RaidTimeline;
        if (raid.Length < 3) return;

        var s = Chrome.Scale;
        var dl = ImGui.GetWindowDrawList();
        var dispName = this.Display(row.Name);
        fight.PlayerTimelines.TryGetValue(dispName, out var pBins);
        var jobCol = this.ColourOf(row);

        Chrome.BeginCard();
        Chrome.SectionLabel("DPS Timeline");
        ImGui.SameLine(0f, 12f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Raid DPS (slate)  ·  Selected Player (job color)  ·  Deaths (red ticks)");

        ImGui.Dummy(new Vector2(0f, 4f * s));
        var w = Chrome.CardInnerWidth;
        var h = 76f * s;
        var min = ImGui.GetCursorScreenPos();
        var max = new Vector2(min.X + w, min.Y + h);

        dl.AddRectFilled(min, max, Neon.U(Neon.Bezel), 6f * s);
        dl.AddRect(min, max, Neon.U(Neon.Edge), 6f * s, ImDrawFlags.None, MathF.Max(1f, s));

        var maxRaid = 1.0;
        foreach (var v in raid) if (v > maxRaid) maxRaid = v;

        var padX = 6f * s;
        var padY = 8f * s;
        var plotW = MathF.Max(20f, w - padX * 2f);
        var plotH = MathF.Max(20f, h - padY * 2f);
        var stepX = plotW / Math.Max(1, raid.Length - 1);

        if (fight.Seconds > 1.0)
        {
            foreach (var (dOff, _, isWipe) in fight.DeathOrder)
            {
                var frac = Math.Clamp((float)(dOff.TotalSeconds / fight.Seconds), 0f, 1f);
                var dx = min.X + padX + plotW * frac;
                dl.AddLine(new Vector2(dx, min.Y + 2f * s), new Vector2(dx, max.Y - 2f * s),
                           Neon.U(Neon.Red with { W = isWipe ? 0.25f : 0.65f }), MathF.Max(1f, s));
            }
        }

        var raidCol = Neon.U(new Vector4(0.55f, 0.62f, 0.72f, 0.55f));
        for (var i = 1; i < raid.Length; i++)
        {
            var x0 = min.X + padX + stepX * (i - 1);
            var y0 = max.Y - padY - (float)(raid[i - 1] / maxRaid) * plotH;
            var x1 = min.X + padX + stepX * i;
            var y1 = max.Y - padY - (float)(raid[i] / maxRaid) * plotH;
            dl.AddLine(new Vector2(x0, y0), new Vector2(x1, y1), raidCol, MathF.Max(1.5f, 1.5f * s));
        }

        if (pBins is not null && pBins.Length == raid.Length)
        {
            var pCol = Neon.U(jobCol with { W = 0.92f });
            for (var i = 1; i < pBins.Length; i++)
            {
                var x0 = min.X + padX + stepX * (i - 1);
                var y0 = max.Y - padY - (float)(pBins[i - 1] / maxRaid) * plotH;
                var x1 = min.X + padX + stepX * i;
                var y1 = max.Y - padY - (float)(pBins[i] / maxRaid) * plotH;
                dl.AddLine(new Vector2(x0, y0), new Vector2(x1, y1), pCol, MathF.Max(2f, 2f * s));
            }
        }

        ImGui.Dummy(new Vector2(w, h));
        if (ImGui.IsItemHovered())
        {
            var mx = ImGui.GetIO().MousePos.X;
            var idx = Math.Clamp((int)MathF.Round((mx - (min.X + padX)) / MathF.Max(1f, stepX)), 0, raid.Length - 1);
            var sec = idx * FightAbilities.TimelineBinSeconds;
            var cx = min.X + padX + stepX * idx;
            dl.AddLine(new Vector2(cx, min.Y + 2f * s), new Vector2(cx, max.Y - 2f * s), Neon.U(Neon.Accent with { W = 0.8f }), MathF.Max(1f, s));
            var pDps = pBins is not null && idx < pBins.Length ? pBins[idx] : 0;

            List<(int Index, TimeSpan Offset, string Player, bool IsWipe, DeathRecap? Recap)>? nearDeaths = null;
            if (fight.Seconds > 1.0 && fight.DeathOrder.Count > 0)
            {
                var hitRadius = MathF.Max(6f, 6f * s);
                for (var di = 0; di < fight.DeathOrder.Count; di++)
                {
                    var (dOff, dPlayer, isWipe) = fight.DeathOrder[di];
                    var frac = Math.Clamp((float)(dOff.TotalSeconds / fight.Seconds), 0f, 1f);
                    var dx = min.X + padX + plotW * frac;
                    if (MathF.Abs(mx - dx) > hitRadius) continue;

                    dl.AddLine(new Vector2(dx, min.Y + 1f * s), new Vector2(dx, max.Y - 1f * s),
                               Neon.U(Neon.Red), MathF.Max(2f, 2f * s));

                    nearDeaths ??= new List<(int, TimeSpan, string, bool, DeathRecap?)>();
                    nearDeaths.Add((di, dOff, dPlayer, isWipe, FindDeathRecap(fight, dPlayer, dOff)));
                }
            }

            if (!ImGui.IsPopupOpen("##dm_death_wave"))
            {
                var vp = ImGui.GetMainViewport();
                var mouse = ImGui.GetIO().MousePos;
                var flipLeft = mouse.X > vp.Pos.X + vp.Size.X * 0.5f;
                ImGui.SetNextWindowPos(
                    new Vector2(flipLeft ? mouse.X - 14f * s : mouse.X + 14f * s, mouse.Y + 12f * s),
                    ImGuiCond.Always,
                    new Vector2(flipLeft ? 1f : 0f, 0f));
                ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.055f, 0.055f, 0.065f, 0.99f));
                ImGui.PushStyleColor(ImGuiCol.Border, Neon.EdgeStrong);
                ImGui.BeginTooltip();
                ImGui.PopStyleColor(2);
                ImGui.TextUnformatted($"{sec / 60:00}:{sec % 60:00}");
                ImGui.TextColored(Neon.Dim, $"Raid DPS: {Format.Short(raid[idx])}");
                ImGui.TextColored(jobCol, $"{dispName}: {Format.Short(pDps)}");

                if (nearDeaths is { Count: > 0 })
                {
                    ImGui.Separator();
                    var shown = Math.Min(nearDeaths.Count, 6);
                    for (var i = 0; i < shown; i++)
                    {
                        var (_, dOff, dPlayer, isWipe, recap) = nearDeaths[i];
                        var dSec = Math.Max(0, (int)dOff.TotalSeconds);
                        var whoLabel = this.config.AnonymizeNames && !string.Equals(dPlayer, this.localName(), StringComparison.OrdinalIgnoreCase)
                            ? "Player"
                            : dPlayer;
                        var wipeTag = isWipe ? " (wipe)" : string.Empty;
                        ImGui.TextColored(Neon.Red, $"{dSec / 60:00}:{dSec % 60:00}  {whoLabel}{wipeTag}");

                        if (recap is not null && !string.IsNullOrEmpty(recap.KillingBlow))
                            ImGui.TextColored(Neon.Dim, FormatDeathSummary(recap));
                    }

                    if (nearDeaths.Count > shown)
                        ImGui.TextColored(Neon.Dim, $"+{nearDeaths.Count - shown} more deaths");

                    ImGui.TextColored(Neon.Dim, "Click to inspect death wave");
                }

                ImGui.EndTooltip();
            }

            if (nearDeaths is { Count: > 0 } && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {

                var lo = nearDeaths[0].Index;
                var hi = nearDeaths[^1].Index;
                while (lo > 0 && (fight.DeathOrder[lo].Offset - fight.DeathOrder[lo - 1].Offset).TotalSeconds <= 15.0) lo--;
                while (hi + 1 < fight.DeathOrder.Count && (fight.DeathOrder[hi + 1].Offset - fight.DeathOrder[hi].Offset).TotalSeconds <= 15.0) hi++;

                if (lo == hi)
                {
                    this.JumpToPlayerDeathRecap(snap, fight.DeathOrder[lo].Player);
                }
                else
                {
                    var wave = new List<(TimeSpan, string, bool, DeathRecap?)>(hi - lo + 1);
                    for (var wi = lo; wi <= hi; wi++)
                    {
                        var (wOff, wPlayer, wWipe) = fight.DeathOrder[wi];
                        wave.Add((wOff, wPlayer, wWipe, FindDeathRecap(fight, wPlayer, wOff)));
                    }
                    this.deathWavePopup = wave;
                    this.deathWaveAnchor = ImGui.GetIO().MousePos;
                    ImGui.OpenPopup("##dm_death_wave");
                }
            }
        }

        this.DrawDeathWavePopup(snap);

        Chrome.EndCard();
    }

    private void JumpToPlayerDeathRecap(Snapshot snap, string playerName)
    {
        var match = snap.Rows.Find(r => string.Equals(this.Display(r.Name), playerName, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(r.Name, playerName, StringComparison.OrdinalIgnoreCase));
        if (match is null) return;
        this.who = match.Name;
        this.view = View.Damage;
        this.showDeathRecap = true;
        this.showMistakes = false;
        this.damageByTarget = false;
    }

    private static DeathRecap? FindDeathRecap(FightAbilities fight, string player, TimeSpan offset)
    {
        if (!fight.DeathRecaps.TryGetValue(player, out var recaps)) return null;
        DeathRecap? best = null;
        var bestDiff = double.MaxValue;
        foreach (var r in recaps)
        {
            var diff = Math.Abs((r.FightOffset - offset).TotalSeconds);
            if (diff < bestDiff && diff <= 3.0)
            {
                bestDiff = diff;
                best = r;
            }
        }
        return best;
    }

    private static string FormatDeathSummary(DeathRecap recap)
    {
        var killLine = $"  {recap.KillingBlow}";
        if (!string.IsNullOrEmpty(recap.Killer)) killLine += $" ({recap.Killer})";
        for (var e = recap.Events.Count - 1; e >= 0; e--)
        {
            if (!recap.Events[e].IsHeal && recap.Events[e].Amount > 0)
            {
                killLine += $"  -{Format.Short(recap.Events[e].Amount)}";
                if (!string.IsNullOrEmpty(recap.Events[e].Mits))
                    killLine += $"  [{recap.Events[e].Mits}]";
                break;
            }
        }
        return killLine;
    }

    private void DrawDeathWavePopup(Snapshot snap)
    {
        if (this.deathWavePopup is not { Count: > 0 } wave) return;

        var s = Chrome.Scale;
        var vp = ImGui.GetMainViewport();
        var openLeft = this.deathWaveAnchor.X > vp.Pos.X + vp.Size.X * 0.5f;
        ImGui.SetNextWindowPos(
            new Vector2(openLeft ? this.deathWaveAnchor.X - 8f * s : this.deathWaveAnchor.X + 8f * s, this.deathWaveAnchor.Y + 8f * s),
            ImGuiCond.Appearing,
            new Vector2(openLeft ? 1f : 0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.055f, 0.055f, 0.065f, 0.99f));
        ImGui.PushStyleColor(ImGuiCol.Border, Neon.EdgeStrong);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f * s, 10f * s));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f * s);

        var open = ImGui.BeginPopup("##dm_death_wave");
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
        if (!open) return;

        var popPos = ImGui.GetWindowPos();
        var popSize = ImGui.GetWindowSize();
        var tipOnLeft = popPos.X + popSize.X * 0.5f > vp.Pos.X + vp.Size.X * 0.5f;

        var firstSec = Math.Max(0, (int)wave[0].Offset.TotalSeconds);
        var lastSec = Math.Max(0, (int)wave[^1].Offset.TotalSeconds);
        using (Chrome.PushLabelFont())
        {
            ImGui.TextColored(Neon.Red, $"DEATH WAVE  ·  {firstSec / 60:00}:{firstSec % 60:00} - {lastSec / 60:00}:{lastSec % 60:00}  ({wave.Count} deaths)");
            ImGui.TextColored(Neon.Dim, "Hover a player to preview recap  ·  Click to open full Death Recap");
        }
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, 2f * s));

        var dl = ImGui.GetWindowDrawList();
        var rowW = 340f * s;
        var rowH = 38f * s;

        for (var i = 0; i < wave.Count; i++)
        {
            var (dOff, dPlayer, isWipe, recap) = wave[i];
            var dSec = Math.Max(0, (int)dOff.TotalSeconds);
            var whoLabel = this.config.AnonymizeNames && !string.Equals(dPlayer, this.localName(), StringComparison.OrdinalIgnoreCase)
                ? "Player"
                : dPlayer;

            var match = snap.Rows.Find(r => string.Equals(this.Display(r.Name), dPlayer, StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(r.Name, dPlayer, StringComparison.OrdinalIgnoreCase));
            var nameCol = match is not null ? this.ColourOf(match) : Neon.Body;

            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"##dw_row_{i}", new Vector2(rowW, rowH));
            var hovered = ImGui.IsItemHovered();

            if (hovered)
            {
                dl.AddRectFilled(pos, pos + new Vector2(rowW, rowH), Neon.U(Neon.WellHover), 5f * s);
                dl.AddRect(pos, pos + new Vector2(rowW, rowH), Neon.U(Neon.Red with { W = 0.55f }), 5f * s, ImDrawFlags.None, MathF.Max(1f, s));
            }
            else if (i % 2 == 1)
            {
                dl.AddRectFilled(pos, pos + new Vector2(rowW, rowH), Neon.U(Neon.Well with { W = 0.45f }), 5f * s);
            }

            var timeStr = $"{dSec / 60:00}:{dSec % 60:00}";
            Chrome.TextAt(pos + new Vector2(8f * s, 4f * s), timeStr, Neon.Red);
            var nameX = pos.X + 8f * s + ImGui.CalcTextSize(timeStr).X + 8f * s;
            Chrome.TextAt(new Vector2(nameX, pos.Y + 4f * s), whoLabel, nameCol);
            if (isWipe)
            {
                using (Chrome.PushLabelFont())
                {
                    var wTag = "(wipe)";
                    var wW = ImGui.CalcTextSize(wTag).X;
                    Chrome.TextAt(new Vector2(pos.X + rowW - wW - 8f * s, pos.Y + 5f * s), wTag, Neon.Dim);
                }
            }

            var detail = recap is not null && !string.IsNullOrEmpty(recap.KillingBlow)
                ? FormatDeathSummary(recap).TrimStart()
                : "Died";
            using (Chrome.PushLabelFont())
                Chrome.TextAt(pos + new Vector2(8f * s, 21f * s), Chrome.Fit(detail, rowW - 16f * s), Neon.Dim);

            if (hovered && recap is not null && recap.Events.Count > 0)
            {
                var ts = Chrome.TextScale;
                ImGui.SetNextWindowPos(
                    new Vector2(tipOnLeft ? popPos.X - 8f * s : popPos.X + popSize.X + 8f * s, pos.Y),
                    ImGuiCond.Always,
                    new Vector2(tipOnLeft ? 1f : 0f, 0f));
                ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(0.055f, 0.055f, 0.065f, 0.99f));
                ImGui.PushStyleColor(ImGuiCol.Border, Neon.EdgeStrong);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f * s, 10f * s));
                ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f * s);
                ImGui.BeginTooltip();
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor(2);

                ImGui.TextColored(nameCol, $"{whoLabel}  ·  {timeStr}");
                ImGui.Dummy(new Vector2(0f, 4f * s));

                var tipFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                             | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX
                             | ImGuiTableFlags.NoSavedSettings;
                if (ImGui.BeginTable("##dw_tip_tbl", 5, tipFlags))
                {
                    ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 46f * ts);
                    ImGui.TableSetupColumn("Ability", ImGuiTableColumnFlags.WidthFixed, 130f * ts);
                    ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 68f * ts);
                    ImGui.TableSetupColumn("HP After", ImGuiTableColumnFlags.WidthFixed, 106f * ts);
                    ImGui.TableSetupColumn("Mits", ImGuiTableColumnFlags.WidthFixed, 180f * ts);
                    ImGui.TableHeadersRow();

                    var start = Math.Max(0, recap.Events.Count - 6);
                    var deathAt = recap.Events[^1].At;
                    for (var e = start; e < recap.Events.Count; e++)
                    {
                        var ev = recap.Events[e];
                        var rel = (ev.At - deathAt).TotalSeconds;
                        var sign = ev.IsHeal ? "+" : "-";
                        var col = ev.IsHeal ? Neon.Green : Neon.Red;

                        ImGui.TableNextRow();

                        ImGui.TableSetColumnIndex(0);
                        ImGui.TextColored(Neon.Dim, $"{rel:0.0}s");

                        ImGui.TableSetColumnIndex(1);
                        ImGui.TextUnformatted(Chrome.Fit(ev.Ability, 126f * ts));

                        ImGui.TableSetColumnIndex(2);
                        var amtText = $"{sign}{Format.Short(ev.Amount)}";
                        var amtW = ImGui.CalcTextSize(amtText).X;
                        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - amtW));
                        ImGui.TextColored(col, amtText);

                        ImGui.TableSetColumnIndex(3);
                        if (ev.MaxHp > 0)
                        {
                            var pct = Math.Clamp(ev.HpAfter * 100.0 / ev.MaxHp, 0.0, 100.0);
                            var hpText = $"{Format.Short(ev.HpAfter)} ({pct:0}%)";
                            var hpW = ImGui.CalcTextSize(hpText).X;
                            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - hpW));
                            ImGui.TextColored(pct <= 25.0 ? Neon.Red : pct <= 60.0 ? Neon.Amber : Neon.Body, hpText);
                        }
                        else
                        {
                            RightAligned("-");
                        }

                        ImGui.TableSetColumnIndex(4);
                        ImGui.TextColored(Neon.Amber, string.IsNullOrEmpty(ev.Mits) ? "-" : Chrome.Fit(ev.Mits, 176f * ts));
                    }

                    ImGui.EndTable();
                }

                ImGui.EndTooltip();
            }

            if (clicked)
            {
                this.JumpToPlayerDeathRecap(snap, dPlayer);
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.EndPopup();
    }

    private void DrawTargetSplit(Snapshot snap, MeterRow row, FightAbilities fight)
    {
        var dispName = this.Display(row.Name);
        if (!fight.TargetSplits.TryGetValue(dispName, out var list) || list.Count == 0)
        {
            ImGui.TextColored(Neon.Dim, "No per-target damage recorded for this player.");
            return;
        }

        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var dl = ImGui.GetWindowDrawList();
        var seconds = Math.Max(1.0, fight.Seconds > 0 ? fight.Seconds : snap.DurationSeconds);
        var total = 0d;
        var maxDmg = 1d;
        foreach (var t in list)
        {
            total += t.Damage;
            if (t.Damage > maxDmg) maxDmg = t.Damage;
        }
        var colour = this.ColourOf(row);

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                  | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        if (ImGui.BeginTable("##dm_targets", 5, flags, new Vector2(Chrome.CardInnerWidth, 0f)))
        {
            ImGui.TableSetupColumn("Target", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("Hits", ImGuiTableColumnFlags.WidthFixed, 54f * ts);
            ImGui.TableSetupColumn("Avg Hit", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("DPS", ImGuiTableColumnFlags.WidthFixed, 74f * ts);
            ImGui.TableHeadersRow();

            var lineH = ImGui.GetTextLineHeight();
            foreach (var item in list)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(item.Target);

                ImGui.TableSetColumnIndex(1);
                var cell = ImGui.GetCursorScreenPos();
                var room = ImGui.GetContentRegionAvail().X;
                var pct = total > 0 ? $"{item.Damage * 100.0 / total:N1}%" : "0.0%";
                var val = Format.Short(item.Damage);
                var pctW = 54f * ts;
                var valW = ImGui.CalcTextSize(val).X;
                var barLeft = cell.X + pctW;
                var barAvail = MathF.Max(0f, room - pctW - valW - 10f * s);
                var barLen = barAvail * (float)(item.Damage / maxDmg);
                Chrome.TextAt(cell, pct, Neon.Dim);
                if (barLen > 1f)
                {
                    var bh = MathF.Max(6f, lineH * 0.55f);
                    var bt = cell.Y + (lineH - bh) * 0.5f;
                    dl.AddRectFilled(new Vector2(barLeft, bt), new Vector2(barLeft + barLen, bt + bh), Neon.U(colour), 2f * s);
                }
                Chrome.TextAt(new Vector2(cell.X + room - valW, cell.Y), val, Neon.Body);
                ImGui.Dummy(new Vector2(room, lineH));

                ImGui.TableSetColumnIndex(2);
                RightAligned(item.Hits.ToString("N0"));
                ImGui.TableSetColumnIndex(3);
                RightAligned(item.Hits > 0 ? Format.Short(item.Damage / item.Hits) : "-");
                ImGui.TableSetColumnIndex(4);
                RightAligned(Format.Short(item.Damage / seconds));
            }
            ImGui.EndTable();
        }
    }

    private void DrawMistakesRecap(List<MistakeEvent> mistakes)
    {
        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var dl = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                  | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        if (ImGui.BeginTable("##dm_mistakes_tbl", 4, flags, new Vector2(Chrome.CardInnerWidth, 0f)))
        {
            ImGui.TableSetupColumn("Pull Time", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("Debuff", ImGuiTableColumnFlags.WidthFixed, 150f * ts);
            ImGui.TableSetupColumn("Caused By", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 1.0f);
            ImGui.TableHeadersRow();

            foreach (var m in mistakes)
            {
                ImGui.TableNextRow();

                ImGui.TableSetColumnIndex(0);
                var stamp = $"{(int)m.FightOffset.TotalMinutes:00}:{m.FightOffset.Seconds:00}";
                ImGui.TextColored(Neon.Dim, stamp);

                ImGui.TableSetColumnIndex(1);
                var stackTag = m.Stacks > 1 ? $" x{m.Stacks}" : string.Empty;
                ImGui.TextColored(m.Kind == "Damage Down" ? Neon.Red : Neon.Amber, $"{m.Kind}{stackTag}");

                ImGui.TableSetColumnIndex(2);
                if (!string.IsNullOrEmpty(m.Ability))
                {
                    var p = ImGui.GetCursorScreenPos();
                    var used = Abilities.Icon(dl, p, lineH, m.Ability);
                    if (used > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + used + 5f * s);
                    ImGui.TextUnformatted(m.Ability);
                }
                else
                {
                    ImGui.TextColored(Neon.Dim, "-");
                }

                ImGui.TableSetColumnIndex(3);
                ImGui.TextColored(Neon.Dim, string.IsNullOrEmpty(m.Source) ? "-" : m.Source);
            }

            ImGui.EndTable();
        }
    }

    private void DrawDeathRecap(List<DeathRecap> recaps)
    {
        var s = Chrome.Scale;
        var ts = Chrome.TextScale;

        for (var d = 0; d < recaps.Count; d++)
        {
            var rec = recaps[d];
            var off = $"{(int)rec.FightOffset.TotalMinutes:00}:{rec.FightOffset.Seconds:00}";
            var header = $"Death #{d + 1} at {off}  —  {rec.KillingBlow}" + (string.IsNullOrEmpty(rec.Killer) ? string.Empty : $" ({rec.Killer})");
            ImGui.TextColored(Neon.Red, header);
            ImGui.Spacing();

            if (rec.Events.Count == 0)
            {
                ImGui.TextColored(Neon.Dim, "No incoming hits or heals recorded in the 15s before this death.");
                ImGui.Spacing();
                continue;
            }

            var deathAt = rec.Events[^1].At;
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                      | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
            if (ImGui.BeginTable($"##dm_drecap_{d}", 6, flags, new Vector2(Chrome.CardInnerWidth, 0f)))
            {
                ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 54f * ts);
                ImGui.TableSetupColumn("Ability", ImGuiTableColumnFlags.WidthStretch, 1.3f);
                ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
                ImGui.TableSetupColumn("Mits", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("HP After", ImGuiTableColumnFlags.WidthFixed, 116f * ts);
                ImGui.TableHeadersRow();

                var dl = ImGui.GetWindowDrawList();
                var lineH = ImGui.GetTextLineHeight();
                foreach (var ev in rec.Events)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var rel = (ev.At - deathAt).TotalSeconds;
                    ImGui.TextColored(Neon.Dim, $"{rel:0.0}s");

                    ImGui.TableSetColumnIndex(1);
                    var p = ImGui.GetCursorScreenPos();
                    var used = Abilities.Icon(dl, p, lineH, ev.Ability);
                    if (used > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + used + 5f * s);
                    ImGui.TextUnformatted(ev.Ability);

                    ImGui.TableSetColumnIndex(2);
                    ImGui.TextColored(Neon.Dim, ev.Source);

                    ImGui.TableSetColumnIndex(3);
                    var amtText = ev.IsHeal ? $"+{Format.Short(ev.Amount)}" : $"-{Format.Short(ev.Amount)}";
                    var amtW = ImGui.CalcTextSize(amtText).X;
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - amtW));
                    ImGui.TextColored(ev.IsHeal ? Neon.Green : Neon.Red, amtText);

                    ImGui.TableSetColumnIndex(4);
                    ImGui.TextColored(Neon.Amber, string.IsNullOrEmpty(ev.Mits) ? "-" : ev.Mits);

                    ImGui.TableSetColumnIndex(5);
                    var hpPct = ev.MaxHp > 0 ? Math.Clamp(ev.HpAfter * 100.0 / ev.MaxHp, 0.0, 100.0) : 0.0;
                    var hpText = ev.MaxHp > 0 ? $"{Format.Short(ev.HpAfter)} ({hpPct:0}%)" : "-";
                    var hpW = ImGui.CalcTextSize(hpText).X;
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - hpW));
                    ImGui.TextColored(hpPct <= 25.0 ? Neon.Red : hpPct <= 60.0 ? Neon.Amber : Neon.Body, hpText);
                }
                ImGui.EndTable();
            }

            ImGui.Spacing();
        }
    }

    private void EnsureCompareTarget()
    {
        if (this.snapshot is not { } snapA) return;
        var recent = this.history.Recent();

        if (this.compareSnapB is null || ReferenceEquals(this.compareSnapB, snapA) || !recent.Contains(this.compareSnapB))
        {
            this.compareSnapB = recent.Find(x => !ReferenceEquals(x, snapA) && !IsPvp(x)
                                              && string.Equals(x.Title, snapA.Title, StringComparison.OrdinalIgnoreCase))
                             ?? recent.Find(x => !ReferenceEquals(x, snapA) && !IsPvp(x))
                             ?? snapA;
        }

        if (this.compareSnapB is { } snapB)
        {
            if (snapB.Rows.Find(r => r.Name == this.compareWhoB) is null)
            {
                this.compareWhoB = snapB.Rows.Find(r => r.Name == this.who)?.Name
                                ?? snapB.Rows.Find(r => r.IsSelf)?.Name
                                ?? snapB.Rows.Find(r => !IinactLink.IsNpc(r))?.Name
                                ?? string.Empty;
            }
            this.LoadCompareB(snapB);
        }
    }

    private void LoadCompareB(Snapshot snapB)
    {
        if (ReferenceEquals(this.compareAbilitiesBFor, snapB)) return;
        this.compareCancel?.Cancel();
        this.compareCancel = new CancellationTokenSource();
        this.compareAbilitiesBFor = snapB;
        this.compareAbilitiesB = string.IsNullOrEmpty(snapB.LogFile) || IsPvp(snapB)
            ? null
            : LogReader.ReadAsync(snapB, this.localName(), this.compareCancel.Token);
    }

    private void DrawCompareView()
    {
        if (this.snapshot is not { } snapA)
        {
            Chrome.BeginCard();
            ImGui.TextColored(Neon.Dim, "Open an encounter first to compare pulls or players.");
            Chrome.EndCard();
            return;
        }

        this.EnsureCompareTarget();
        var s = Chrome.Scale;
        var ts = Chrome.TextScale;
        var recent = this.history.Recent();
        var snapB = this.compareSnapB ?? snapA;

        Chrome.BeginCard();
        Chrome.SectionLabel("Compare");
        ImGui.SameLine(0f, 12f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Defaults to Pull-vs-Pull Self Compare on the same boss");
        ImGui.Dummy(new Vector2(0f, 6f * s));

        var colW = (Chrome.CardInnerWidth - 16f * s) * 0.5f;
        ImGui.TextColored(Neon.Accent, $"A: {snapA.Title} ({snapA.Duration})  ·  {this.Display(this.who)}");
        ImGui.SameLine(colW + 16f * s);
        ImGui.TextColored(Neon.Amber, $"B: {snapB.Title} ({snapB.Duration})  ·  {this.Display(this.compareWhoB)}");

        ImGui.SetNextItemWidth(colW * 0.55f);
        var pullBLabel = $"{snapB.StartedAt:HH:mm} {snapB.Title} ({snapB.Duration})";
        if (ImGui.BeginCombo("##dm_cmp_pullb", pullBLabel))
        {
            for (var i = 0; i < recent.Count; i++)
            {
                var seg = recent[i];
                if (IsPvp(seg)) continue;
                var lbl = $"{seg.StartedAt:MM/dd HH:mm}  {seg.Title}  ({seg.Duration})##cmp_p_{i}";
                if (ImGui.Selectable(lbl, ReferenceEquals(seg, snapB)))
                {
                    this.compareSnapB = seg;
                    snapB = seg;
                    this.compareWhoB = seg.Rows.Find(r => r.Name == this.who)?.Name
                                    ?? seg.Rows.Find(r => r.IsSelf)?.Name
                                    ?? seg.Rows.Find(r => !IinactLink.IsNpc(r))?.Name
                                    ?? string.Empty;
                    this.LoadCompareB(seg);
                }
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine(0f, 8f * s);
        ImGui.SetNextItemWidth(colW * 0.42f);
        if (ImGui.BeginCombo("##dm_cmp_whob", this.Display(this.compareWhoB)))
        {
            foreach (var r in snapB.Rows)
            {
                if (IinactLink.IsNpc(r)) continue;
                if (ImGui.Selectable($"{this.Display(r.Name)} ({r.Job})##cmp_w_{r.Name}", r.Name == this.compareWhoB))
                    this.compareWhoB = r.Name;
            }
            ImGui.EndCombo();
        }
        Chrome.EndCard();

        var rowA = snapA.Rows.Find(r => r.Name == this.who);
        var rowB = snapB.Rows.Find(r => r.Name == this.compareWhoB);
        if (rowA is null || rowB is null) return;

        var fightA = this.abilities is { IsCompletedSuccessfully: true } ta && ta.Result.Problem is null ? ta.Result : null;
        var fightB = ReferenceEquals(snapA, snapB)
            ? fightA
            : (this.compareAbilitiesB is { IsCompletedSuccessfully: true } tb && tb.Result.Problem is null ? tb.Result : null);

        var nameA = this.Display(rowA.Name);
        var nameB = this.Display(rowB.Name);

        Chrome.BeginCard();
        var dl = ImGui.GetWindowDrawList();
        var gap = 10f * s;
        var tileW = (Chrome.CardInnerWidth - gap * 3f) / 4f;
        var tileH = 72f * s;
        var orig = ImGui.GetCursorScreenPos();

        var dpsDiff = rowA.Dps - rowB.Dps;
        DrawHeroTile(dl, orig, tileW, tileH, dpsDiff >= 0 ? Neon.Green : Neon.Red,
                     "DPS DELTA (A - B)", $"{(dpsDiff >= 0 ? "+" : "")}{Format.Short(dpsDiff)}",
                     dpsDiff >= 0 ? Neon.Green : Neon.Red,
                     $"{Format.Short(rowA.Dps)} vs {Format.Short(rowB.Dps)}");

        double? upA = fightA is not null && fightA.GcdUptime.TryGetValue(nameA, out var ua) ? ua : null;
        double? upB = fightB is not null && fightB.GcdUptime.TryGetValue(nameB, out var ub) ? ub : null;
        var upDiff = upA.HasValue && upB.HasValue ? upA.Value - upB.Value : (double?)null;
        DrawHeroTile(dl, new Vector2(orig.X + tileW + gap, orig.Y), tileW, tileH,
                     upDiff is >= 0 ? Neon.Green : upDiff is < 0 ? Neon.Red : Neon.Dim,
                     "GCD UPTIME DELTA",
                     upDiff is { } ud ? $"{(ud >= 0 ? "+" : "")}{ud:0.0}%" : "-",
                     upDiff is >= 0 ? Neon.Green : upDiff is < 0 ? Neon.Red : Neon.Dim,
                     upA.HasValue && upB.HasValue ? $"{upA:0.0}% vs {upB:0.0}%" : "Waiting for logs");

        var critDiff = rowA.CritPct - rowB.CritPct;
        DrawHeroTile(dl, new Vector2(orig.X + (tileW + gap) * 2f, orig.Y), tileW, tileH, Neon.Accent,
                     "CRIT / DH DELTA", $"{(critDiff >= 0 ? "+" : "")}{critDiff:0.0}% Crit", Neon.Body,
                     $"DH {(rowA.DirectHitPct - rowB.DirectHitPct >= 0 ? "+" : "")}{rowA.DirectHitPct - rowB.DirectHitPct:0.0}%");

        var dDiff = rowA.Deaths - rowB.Deaths;
        DrawHeroTile(dl, new Vector2(orig.X + (tileW + gap) * 3f, orig.Y), tileW, tileH,
                     dDiff <= 0 ? Neon.Green : Neon.Red,
                     "DEATHS DELTA", $"{(dDiff > 0 ? "+" : "")}{dDiff}",
                     dDiff <= 0 ? Neon.Green : Neon.Red,
                     $"{rowA.Deaths} vs {rowB.Deaths}");

        ImGui.Dummy(new Vector2(Chrome.CardInnerWidth, tileH));
        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Ability Comparison (Damage Done)");
        ImGui.Dummy(new Vector2(0f, 6f * s));

        if (fightA is null || fightB is null)
        {
            ImGui.TextColored(Neon.Dim, "Loading ability logs for both pulls...");
            Chrome.EndCard();
            return;
        }

        var mapA = new Dictionary<string, AbilityLine>(StringComparer.OrdinalIgnoreCase);
        if (fightA.Damage.TryGetValue(nameA, out var listA))
            foreach (var l in listA) mapA[l.Name] = l;

        var mapB = new Dictionary<string, AbilityLine>(StringComparer.OrdinalIgnoreCase);
        if (fightB.Damage.TryGetValue(nameB, out var listB))
            foreach (var l in listB) mapB[l.Name] = l;

        var allNames = new HashSet<string>(mapA.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var k in mapB.Keys) allNames.Add(k);

        var secA = Math.Max(1.0, fightA.Seconds);
        var secB = Math.Max(1.0, fightB.Seconds);

        var merged = new List<(string Name, AbilityLine? A, AbilityLine? B)>(allNames.Count);
        foreach (var n in allNames)
            merged.Add((n, mapA.GetValueOrDefault(n), mapB.GetValueOrDefault(n)));
        merged.Sort((x, y) => Math.Max(y.A?.Amount ?? 0, y.B?.Amount ?? 0).CompareTo(Math.Max(x.A?.Amount ?? 0, x.B?.Amount ?? 0)));

        var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH
                  | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings;
        if (ImGui.BeginTable("##dm_cmp_tbl", 7, flags, new Vector2(Chrome.CardInnerWidth, 0f)))
        {
            ImGui.TableSetupColumn("Ability", ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn("Casts A", ImGuiTableColumnFlags.WidthFixed, 62f * ts);
            ImGui.TableSetupColumn("Casts B", ImGuiTableColumnFlags.WidthFixed, 62f * ts);
            ImGui.TableSetupColumn("Δ Casts", ImGuiTableColumnFlags.WidthFixed, 60f * ts);
            ImGui.TableSetupColumn("DPS A", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("DPS B", ImGuiTableColumnFlags.WidthFixed, 76f * ts);
            ImGui.TableSetupColumn("Δ DPS", ImGuiTableColumnFlags.WidthFixed, 78f * ts);
            ImGui.TableHeadersRow();

            var lineH = ImGui.GetTextLineHeight();
            foreach (var (abName, a, b) in merged)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                var p = ImGui.GetCursorScreenPos();
                var used = Abilities.Icon(dl, p, lineH, abName);
                if (used > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + used + 5f * s);
                ImGui.TextUnformatted(abName);

                var cA = a?.Casts ?? 0;
                var cB = b?.Casts ?? 0;
                var dc = cA - cB;
                var dA = (a?.Amount ?? 0) / secA;
                var dB = (b?.Amount ?? 0) / secB;
                var dd = dA - dB;

                ImGui.TableSetColumnIndex(1);
                RightAligned(cA.ToString());
                ImGui.TableSetColumnIndex(2);
                RightAligned(cB.ToString());
                ImGui.TableSetColumnIndex(3);
                var dcText = dc == 0 ? "-" : $"{(dc > 0 ? "+" : "")}{dc}";
                var dcW = ImGui.CalcTextSize(dcText).X;
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - dcW));
                ImGui.TextColored(dc > 0 ? Neon.Green : dc < 0 ? Neon.Red : Neon.Dim, dcText);

                ImGui.TableSetColumnIndex(4);
                RightAligned(Format.Short(dA));
                ImGui.TableSetColumnIndex(5);
                RightAligned(Format.Short(dB));
                ImGui.TableSetColumnIndex(6);
                var ddText = Math.Abs(dd) < 1 ? "-" : $"{(dd > 0 ? "+" : "")}{Format.Short(dd)}";
                var ddW = ImGui.CalcTextSize(ddText).X;
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, ImGui.GetContentRegionAvail().X - ddW));
                ImGui.TextColored(dd > 1 ? Neon.Green : dd < -1 ? Neon.Red : Neon.Dim, ddText);
            }
            ImGui.EndTable();
        }

        Chrome.EndCard();
    }

    public void Dispose()
    {
        this.cancel?.Cancel();
        this.compareCancel?.Cancel();
    }
}
