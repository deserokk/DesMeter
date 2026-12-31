using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using DesMeter.UI;

namespace DesMeter;

internal sealed class OptionsWindow : Window
{
    private readonly Configuration config;
    private readonly IinactLink link;
    private readonly List<MeterWindow> meters;
    private readonly Chrome.WindowScaler scaler = new(new Vector2(620, 420), new Vector2(700, 540), new Vector2(1050, 1000));

    private Section section = Section.Meter;
    private float? pendingScale;
    private DateTime copiedRepoUntil = DateTime.MinValue;
    private bool dirty;

    internal bool Minimized { get; set; }

    internal MeterSettings? Target { get; set; }

    internal Action? Clear { get; set; }
    internal Action? AddWindow { get; set; }
    internal Action<MeterSettings>? CloseWindow { get; set; }
    internal Action? OpenHistory { get; set; }

    internal void OpenGeneral()
    {
        this.section = Section.General;
        this.Minimized = false;
        this.IsOpen = true;
    }

    private List<LogFileInfo>? cachedLogs;
    private DateTime logsRefreshedAt = DateTime.MinValue;
    private int selectedLogIndex;
    private bool importingLog;
    private string importStatus = string.Empty;
    private string pruneStatus = string.Empty;

    private enum Section
    {
        Meter,
        General,
        Interface,
    }

    private static readonly (Section Id, string NavId, FontAwesomeIcon Icon, string Label)[] Sections =
    {
        (Section.Meter,     "dm_nav_0", FontAwesomeIcon.ChartBar, "Meter"),
        (Section.General,   "dm_nav_1", FontAwesomeIcon.SlidersH, "General"),
        (Section.Interface, "dm_nav_2", FontAwesomeIcon.Palette,  "Interface"),
    };

    private static readonly (Metric Metric, string Label)[] Metrics =
    {
        (Metric.Damage,       "Damage Done"),
        (Metric.Rdps,         "rDPS (Beta)"),
        (Metric.Healing,      "Healing Done"),
        (Metric.Overhealing,  "Overhealing"),
        (Metric.DamageTaken,  "Damage Taken"),
        (Metric.HealingTaken, "Healing Taken"),
    };

    private static readonly string[] SwatchIds = CreateSwatchIds();

    private static string[] CreateSwatchIds()
    {
        var ids = new string[Neon.Presets.Length];
        for (var i = 0; i < ids.Length; i++) ids[i] = $"dm_sw_{i}";
        return ids;
    }

    internal OptionsWindow(Configuration config, IinactLink link, List<MeterWindow> meters)
        : base("DesMeter Settings###DesMeterOptions")
    {
        this.config = config;
        this.link = link;
        this.meters = meters;
        this.RespectCloseHotkey = true;
        this.Flags = ImGuiWindowFlags.NoTitleBar
                   | ImGuiWindowFlags.NoCollapse
                   | ImGuiWindowFlags.NoBackground
                   | ImGuiWindowFlags.NoScrollbar
                   | ImGuiWindowFlags.NoScrollWithMouse;
    }

    public override bool DrawConditions()
        => Plugin.ClientState.IsLoggedIn
        && !Plugin.GameGui.GameUiHidden
        && !Plugin.Condition[ConditionFlag.BetweenAreas]
        && !Plugin.Condition[ConditionFlag.BetweenAreas51]
        && !Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
        && !Plugin.Condition[ConditionFlag.WatchingCutscene]
        && !Plugin.Condition[ConditionFlag.WatchingCutscene78];

    public override void OnClose()
    {
        KeyPicker.Reset();
        this.pendingScale = null;
    }

    public override void PreDraw()
    {
        Neon.Push();
        this.scaler.PreDraw(this.Minimized);
    }

    public override void PostDraw() => Neon.Pop();

    public override void Draw()
    {
        using var surface = Chrome.PushSurface();
        var pos = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        this.scaler.Record(size, this.Minimized);
        Chrome.PaintShell(pos, size);

        if (this.Minimized)
        {
            var min = true;
            if (Chrome.WindowHeader("DesMeter", "Settings", ref min, out _, out _))
                this.IsOpen = false;
            this.Minimized = min;
            return;
        }

        var draw = ImGui.GetWindowDrawList();
        var railW = Chrome.RailWidth;
        var stroke = MathF.Max(1f, Chrome.Scale);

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

        ImGui.SetCursorPos(Vector2.Zero);
        if (ImGui.BeginChild("##dm_rail", new Vector2(railW, size.Y), false,
                             ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var pad = Chrome.Pad;
            var railPadX = pad * 0.75f;
            var railRowW = railW - railPadX * 2f;
            var y = pos.Y + pad;

            using (Chrome.PushTitleFont())
            {
                Chrome.TrackedCaps(new Vector2(pos.X + pad, y), "DESMETER", Neon.Accent, tracking: 0.08f);
                y += ImGui.GetTextLineHeight() + 2f * Chrome.Scale;
            }

            using (Chrome.PushLabelFont())
            {
                Chrome.TrackedCaps(new Vector2(pos.X + pad, y), "SETTINGS", Neon.Dim, tracking: 0.12f);
                y += ImGui.GetTextLineHeight() + 10f * Chrome.Scale;
            }

            Chrome.Rule(new Vector2(pos.X + railPadX, y), railRowW);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + railPadX, y + 10f * Chrome.Scale));

            foreach (var (id, navId, icon, label) in Sections)
            {
                ImGui.SetCursorPosX(railPadX);
                if (Chrome.NavRow(navId, icon, label, this.section == id, railRowW))
                    this.section = id;
            }
        }
        ImGui.EndChild();

        var padR = Chrome.Pad;
        var rightLocalX = railW + stroke;
        var rightW = MathF.Max(100f, size.X - rightLocalX);
        var headerH = Chrome.HeaderHeight;
        var rightPos = new Vector2(pos.X + rightLocalX, pos.Y);

        var activeLabel = Sections[(int)this.section].Label;
        using (Chrome.PushTitleFont())
        {
            var titleSize = ImGui.CalcTextSize(activeLabel);
            var titleY = pos.Y + (headerH - titleSize.Y) * 0.5f;
            draw.AddText(new Vector2(rightPos.X + padR, titleY), Neon.U(Neon.Body), activeLabel);
        }

        var btnBox = Chrome.HeaderButtonBox;
        var closeLocalX = size.X - padR - btnBox;
        var minLocalX = closeLocalX - 4f * Chrome.Scale - btnBox;
        var btnLocalY = MathF.Round((headerH - btnBox) * 0.5f);

        ImGui.SetCursorPos(new Vector2(minLocalX, btnLocalY));
        if (Chrome.IconPill("##dm_opt_min", FontAwesomeIcon.ChevronUp, btnBox, Neon.Accent, subtle: true))
            this.Minimized = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Minimize");

        ImGui.SetCursorPos(new Vector2(closeLocalX, btnLocalY));
        if (Chrome.IconPill("##dm_opt_close", FontAwesomeIcon.Times, btnBox, Neon.Accent, subtle: true))
            this.IsOpen = false;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Close");

        Chrome.Rule(new Vector2(rightPos.X + padR, pos.Y + headerH), rightW - padR * 2f);

        this.dirty = false;

        ImGui.SetCursorPos(new Vector2(rightLocalX + padR, headerH + padR * 0.75f));
        var contentSize = new Vector2(rightW - padR * 2f, MathF.Max(40f, size.Y - headerH - padR * 1.5f));
        if (ImGui.BeginChild("##dm_content", contentSize, false))
        {
            if (!this.link.Connected)
                this.DrawIinactBanner();

            switch (this.section)
            {
                case Section.Meter:
                    this.DrawMeterSection();
                    break;
                case Section.General:
                    this.DrawGeneralSection();
                    break;
                case Section.Interface:
                    this.DrawInterfaceSection();
                    break;
            }
        }
        ImGui.EndChild();

        if (this.dirty) this.config.Save();
    }

    private void DrawIinactBanner()
    {
        Chrome.BeginCard();
        var s = Chrome.Scale;
        var dl = ImGui.GetWindowDrawList();
        var dotPos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        dl.AddCircleFilled(new Vector2(dotPos.X + 4f * s, dotPos.Y + lineH * 0.5f), 4f * s, Neon.U(Neon.Amber));
        ImGui.SetCursorScreenPos(new Vector2(dotPos.X + 14f * s, dotPos.Y));
        ImGui.TextColored(Neon.Amber, this.link.Trouble ?? "IINACT is not running.");

        if (!this.link.IinactInstalled)
        {
            ImGui.TextColored(Neon.Dim, "DesMeter requires IINACT to read combat data.");
            if (!string.IsNullOrEmpty(IinactInstaller.Status))
                ImGui.TextColored(IinactInstaller.Failed ? Neon.Red : Neon.Green, IinactInstaller.Status);
            ImGui.Spacing();

            if (Chrome.NeonButton(IinactInstaller.Busy ? "Installing IINACT...##dm_banner_inst" : "Install IINACT##dm_banner_inst",
                                  Neon.Green, primary: true, disabled: IinactInstaller.Busy))
                IinactInstaller.StartInstall();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Adds the IINACT custom repository and installs IINACT automatically.");

            ImGui.SameLine(0f, 8f * s);
            var copied = DateTime.UtcNow < this.copiedRepoUntil;
            if (Chrome.NeonButton(copied ? "Copied Repo URL##dm_banner_copy" : "Copy Repo URL##dm_banner_copy",
                                  copied ? Neon.Green : Neon.Dim, primary: false))
            {
                ImGui.SetClipboardText(IinactLink.RepoUrl);
                this.copiedRepoUntil = DateTime.UtcNow.AddSeconds(2.5);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(IinactLink.RepoUrl);
        }
        else
        {
            ImGui.TextColored(Neon.Dim, "Close the meter with X to keep it out of the way; auto-reopen on combat start stays paused until IINACT connects.");
        }
        Chrome.EndCard(highlighted: true);
    }

    private void DrawMeterSection()
    {
        if (this.Target is null || !this.config.Windows.Contains(this.Target))
            this.Target = this.config.Windows.Count > 0 ? this.config.Windows[0] : null;

        if (this.Target is not { } window)
        {
            Chrome.BeginCard();
            ImGui.TextColored(Neon.Dim, "No meter windows.");
            ImGui.Spacing();
            if (Chrome.NeonButton("New Window##dm_new_empty", Neon.Green, primary: true))
                this.AddWindow?.Invoke();
            Chrome.EndCard();
            return;
        }

        var s = Chrome.Scale;

        Chrome.BeginCard();
        Chrome.SectionLabel("Windows");
        ImGui.Spacing();

        var innerW = Chrome.CardInnerWidth;
        var gap = 6f * s;
        var xUsed = 0f;

        for (var i = 0; i < this.config.Windows.Count; i++)
        {
            var w = this.config.Windows[i];
            var selected = ReferenceEquals(w, window);
            var tag = w.Visible ? $"Window {w.Id}" : $"Window {w.Id} (Hidden)";
            var btnW = ImGui.CalcTextSize(tag).X + 24f * s;

            if (i > 0 && xUsed + gap + btnW <= innerW)
            {
                ImGui.SameLine(0f, gap);
                xUsed += gap;
            }
            else if (i > 0)
            {
                xUsed = 0f;
            }

            if (Chrome.NeonButton($"{tag}##dm_win_{w.Id}", selected ? Neon.Accent : Neon.Dim, primary: selected))
                this.Target = w;

            xUsed += btnW;
        }

        ImGui.Spacing();

        var meter = this.meters.Find(m => ReferenceEquals(m.Settings, window));
        var isVisible = meter?.IsOpen ?? window.Visible;

        if (Chrome.NeonButton(isVisible ? "Hide##dm_hide_win" : "Show##dm_show_win",
                              isVisible ? Neon.Dim : Neon.Green, primary: !isVisible))
        {
            window.Visible = !isVisible;
            if (meter is not null) meter.IsOpen = window.Visible;
            this.dirty = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Toggle this meter window's visibility.");

        ImGui.SameLine(0f, gap);

        var canAdd = this.config.Windows.Count < Configuration.MaxWindows;
        if (Chrome.NeonButton("+ New Window##dm_add_win", Neon.Green, primary: false, disabled: !canAdd))
            this.AddWindow?.Invoke();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(canAdd ? "Duplicate this window's layout into a new meter." : $"Maximum of {Configuration.MaxWindows} windows.");

        ImGui.SameLine(0f, gap);

        if (Chrome.NeonButton(TestBars.Active ? "Stop Test Bars##dm_test_bars" : "Test Bars##dm_test_bars",
                              TestBars.Active ? Neon.Amber : Neon.Dim, primary: TestBars.Active))
            TestBars.Active = !TestBars.Active;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows mock 8-player bars so you can tune layout, fonts, and opacity in town.");

        if (this.config.Windows.Count > 1)
        {
            ImGui.SameLine(0f, gap);
            if (Chrome.NeonButton("Copy Style to All##dm_copy_style", Neon.Dim, primary: false))
            {
                foreach (var other in this.config.Windows)
                    if (!ReferenceEquals(other, window)) other.CopyStyleFrom(window);
                this.dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Applies this window's appearance and behavior settings to every other meter window.");
        }

        ImGui.SameLine(0f, gap);

        var ctrl = ImGui.GetIO().KeyCtrl;
        var canDelete = this.config.Windows.Count > 1;
        if (Chrome.NeonButton("Delete##dm_del_win", Neon.Red, primary: ctrl && canDelete, disabled: !ctrl || !canDelete))
        {
            this.CloseWindow?.Invoke(window);
            this.Target = this.config.Windows.Count > 0 ? this.config.Windows[0] : null;
            Chrome.EndCard();
            return;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(canDelete ? "Hold Ctrl to delete this window." : "Cannot delete the last window.");

        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Display");
        ImGui.Spacing();

        var halfW = (Chrome.CardInnerWidth - gap) * 0.5f;
        for (var i = 0; i < Metrics.Length; i++)
        {
            var (metric, label) = Metrics[i];
            if (i % 2 == 1) ImGui.SameLine(0f, gap);
            var active = window.Metric == metric;
            if (Chrome.NeonButton($"{label}##dm_m_{i}", active ? Neon.Accent : Neon.Dim, primary: active, width: halfW))
            {
                window.Metric = metric;
                this.dirty = true;
            }
        }
        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Layout & Appearance");
        ImGui.Spacing();

        var colGap = 12f * s;
        var colW = (Chrome.CardInnerWidth - colGap) * 0.5f;

        this.PairedSliders(
            colW, colGap,
            "Text Size", "##dm_font", window.FontScale, 0.65f, 1.40f, "%.2f", v => window.FontScale = v,
            "Row Height", "##dm_rowh", window.RowHeight, 0f, 40f, window.RowHeight <= 0f ? "Auto" : "%.0f px", v => window.RowHeight = v,
            tipB: "0 follows text size.");

        ImGui.Spacing();

        this.PairedSliders(
            colW, colGap,
            "Bar Spacing", "##dm_space", window.RowSpacing, 0f, 8f, "%.0f px", v => window.RowSpacing = v,
            "Header Gap", "##dm_hgap", window.HeaderClearance, 0f, 12f, "%.0f px", v => window.HeaderClearance = v);

        ImGui.Spacing();

        var startPos = ImGui.GetCursorScreenPos();
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Header Opacity");
        ImGui.SetNextItemWidth(colW);
        var headerAlpha = window.HeaderAlpha;
        if (ImGui.SliderFloat("##dm_halpha", ref headerAlpha, 0f, 1f, "%.2f"))
            window.HeaderAlpha = headerAlpha;
        if (ImGui.IsItemDeactivatedAfterEdit()) this.dirty = true;
        var afterLeftY = ImGui.GetCursorScreenPos().Y;

        ImGui.SetCursorScreenPos(new Vector2(startPos.X + colW + colGap, startPos.Y));
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Background");
        ImGui.SetCursorScreenPos(new Vector2(startPos.X + colW + colGap, startPos.Y + ImGui.GetTextLineHeight() + 4f * s));
        var bg = window.Background;
        if (ImGui.ColorEdit4("##dm_bg", ref bg,
                             ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.NoInputs))
            window.Background = bg;
        if (ImGui.IsItemDeactivatedAfterEdit()) this.dirty = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Set alpha to 0 for floating bars with header only.");

        ImGui.SetCursorScreenPos(new Vector2(startPos.X, MathF.Max(afterLeftY, ImGui.GetCursorScreenPos().Y)));
        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Behavior");
        ImGui.Spacing();

        var smooth = window.SmoothBars;
        if (Chrome.ToggleRow("##dm_smooth", "Smooth bar animation", ref smooth))
        {
            window.SmoothBars = smooth;
            this.dirty = true;
        }

        var grow = window.GrowUpward;
        if (Chrome.ToggleRow("##dm_up", "Grow upward", ref grow, "Anchors the header at the bottom and grows rows upward."))
        {
            window.GrowUpward = grow;
            this.dirty = true;
        }

        var locked = window.Locked;
        if (Chrome.ToggleRow("##dm_lock", "Lock position & size", ref locked))
        {
            window.Locked = locked;
            this.dirty = true;
        }

        var hideEmpty = window.HideWhenEmpty;
        if (Chrome.ToggleRow("##dm_hideempty", "Hide when empty", ref hideEmpty,
                             "Hides this meter when there are no combat rows to display."))
        {
            window.HideWhenEmpty = hideEmpty;
            this.dirty = true;
        }

        var showCombat = window.ShowOnCombatStart;
        if (Chrome.ToggleRow("##dm_showcombat", "Show when combat starts", ref showCombat,
                             "Automatically reopens this meter if closed when entering combat."))
        {
            window.ShowOnCombatStart = showCombat;
            this.dirty = true;
        }

        var autoHideHdr = window.AutoHideHeaderButtons;
        if (Chrome.ToggleRow("##dm_autohidehdr", "Auto-hide header buttons", ref autoHideHdr,
                             "Hides the meter header icons until hovered, giving encounter titles more room."))
        {
            window.AutoHideHeaderButtons = autoHideHdr;
            this.dirty = true;
        }

        var ctrlClose = window.CloseNeedsCtrl;
        if (Chrome.ToggleRow("##dm_ctrlclose", "Hold Ctrl to show close (X) button", ref ctrlClose,
                             "Prevents accidental mid-pull closes by hiding X unless Ctrl is held."))
        {
            window.CloseNeedsCtrl = ctrlClose;
            this.dirty = true;
        }

        var clickThrough = window.ClickThroughInCombat;
        if (Chrome.ToggleRow("##dm_clickthrough", "Click-through in combat", ref clickThrough,
                             "Ignores mouse clicks on the meter while in combat; full hover/click returns out of combat."))
        {
            window.ClickThroughInCombat = clickThrough;
            this.dirty = true;
        }

        var hideOoc = window.HideOutOfCombat;
        if (Chrome.ToggleRow("##dm_hideooc", "Hide out of combat", ref hideOoc,
                             "Hides this meter whenever you are out of combat (overridden by /desmeter or Test Bars)."))
        {
            window.HideOutOfCombat = hideOoc;
            this.dirty = true;
        }

        var hideOutside = window.HideOutsideDuty;
        if (Chrome.ToggleRow("##dm_hideduty", "Hide outside duties", ref hideOutside,
                             "Hides this meter in towns and open-world zones."))
        {
            window.HideOutsideDuty = hideOutside;
            this.dirty = true;
        }

        var pvp = window.PvpWholeMatch;
        if (Chrome.ToggleRow("##dm_pvp", "PvP whole-match tally", ref pvp, "Accumulates the entire match instead of resetting per skirmish."))
        {
            window.PvpWholeMatch = pvp;
            this.dirty = true;
        }

        var showLb = window.ShowLimitBreak;
        if (Chrome.ToggleRow("##dm_showlb", "Show Limit Break bar", ref showLb))
        {
            window.ShowLimitBreak = showLb;
            this.dirty = true;
        }

        var countLb = window.CountLimitBreak;
        if (Chrome.ToggleRow("##dm_countlb", "Count Limit Break in totals", ref countLb))
        {
            window.CountLimitBreak = countLb;
            this.dirty = true;
        }

        Chrome.EndCard();
    }

    private void DrawGeneralSection()
    {

        Chrome.BeginCard();
        Chrome.SectionLabel("Shared Display");
        ImGui.Spacing();

        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Bar Brightness Ceiling");
        ImGui.SetNextItemWidth(MathF.Min(260f * Chrome.Scale, Chrome.CardInnerWidth));
        var brightness = this.config.BarBrightness;
        if (ImGui.SliderFloat("##dm_bright", ref brightness, 0.25f, 1f, "%.2f"))
            this.config.BarBrightness = brightness;
        if (ImGui.IsItemDeactivatedAfterEdit()) this.dirty = true;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Caps luminance on pale job colors so white row text stays legible.");

        ImGui.Spacing();

        var pets = this.config.CombinePets;
        if (Chrome.ToggleRow("##dm_pets", "Combine pets with owners", ref pets))
        {
            this.config.CombinePets = pets;
            this.dirty = true;
        }

        var teams = this.config.TeamColours;
        if (Chrome.ToggleRow("##dm_teams", "Color by team in PvP", ref teams, "Frontlines and Crystalline Conflict."))
        {
            this.config.TeamColours = teams;
            this.dirty = true;
        }

        var skull = this.config.DeathSkull;
        if (Chrome.ToggleRow("##dm_skull", "Skull icon for deaths", ref skull, "Uses a skull instead of a cross."))
        {
            this.config.DeathSkull = skull;
            this.dirty = true;
        }

        var excludeWipe = this.config.ExcludeWipeDeaths;
        if (Chrome.ToggleRow("##dm_wipedeaths", "Exclude wipe/wall deaths in Breakdown", ref excludeWipe,
                             "On wipes, ignores deaths more than 3s after the initial fatal cluster in the final 30s."))
        {
            this.config.ExcludeWipeDeaths = excludeWipe;
            this.dirty = true;
        }

        var syncSeg = this.config.SyncSegments;
        if (Chrome.ToggleRow("##dm_syncseg", "Sync segments across all windows", ref syncSeg,
                             "Switching segments on one meter switches all sibling meter windows to match."))
        {
            this.config.SyncSegments = syncSeg;
            this.dirty = true;
        }

        var autoLive = this.config.AutoReturnToLive;
        if (Chrome.ToggleRow("##dm_autolive", "Return pinned windows to Live on new pull", ref autoLive,
                             "Automatically switches back to Live when entering combat."))
        {
            this.config.AutoReturnToLive = autoLive;
            this.dirty = true;
        }

        var anon = this.config.AnonymizeNames;
        if (Chrome.ToggleRow("##dm_anon", "Anonymize party names (Streamer Mode)", ref anon,
                             "Replaces other players' names with job labels across meters, Breakdown, and Discord copy."))
        {
            this.config.AnonymizeNames = anon;
            this.dirty = true;
        }

        var shortPulls = this.config.HideShortPulls;
        if (Chrome.ToggleRow("##dm_shortpulls", "Hide pulls under 10s in History & Segments", ref shortPulls,
                             "Filters accidental facepulls out of Segments and Pull Progression."))
        {
            this.config.HideShortPulls = shortPulls;
            this.dirty = true;
        }

        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Toggle Hotkey");
        ImGui.Spacing();

        if (KeyPicker.Draw(this.config))
            this.dirty = true;

        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Encounters");
        ImGui.Spacing();

        if (Chrome.NeonButton("Open Pull History##dm_open_hist", Neon.Accent, primary: false))
            this.OpenHistory?.Invoke();
        ImGui.SameLine(0f, 8f * Chrome.Scale);

        var ctrl = ImGui.GetIO().KeyCtrl;
        if (Chrome.NeonButton("Clear Encounters##dm_clear_all", Neon.Red, primary: ctrl, disabled: !ctrl))
            this.Clear?.Invoke();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hold Ctrl to clear DesMeter's encounter list. IINACT's network log is never touched.");

        Chrome.EndCard();

        this.DrawCombatLogsCard();
    }

    private void DrawCombatLogsCard()
    {
        var s = Chrome.Scale;
        if (this.cachedLogs is null || (DateTime.UtcNow - this.logsRefreshedAt).TotalSeconds > 10)
        {
            this.cachedLogs = LogImporter.ListLogs();
            this.logsRefreshedAt = DateTime.UtcNow;
            if (this.selectedLogIndex >= this.cachedLogs.Count)
                this.selectedLogIndex = Math.Max(0, this.cachedLogs.Count - 1);
        }

        var logs = this.cachedLogs;
        var totalMb = 0d;
        foreach (var l in logs) totalMb += l.SizeBytes / (1024.0 * 1024.0);

        Chrome.BeginCard();
        Chrome.SectionLabel("Combat Logs");
        ImGui.SameLine(0f, 10f * s);
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, logs.Count == 0 ? "No IINACT logs found" : $"{logs.Count} files  ·  {totalMb:0.1} MB");

        ImGui.Spacing();

        if (logs.Count > 0)
        {
            using (Chrome.PushLabelFont())
                ImGui.TextColored(Neon.Dim, "Import Past Log Into History");

            var chosen = logs[this.selectedLogIndex];
            var preview = $"{chosen.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {chosen.SizeBytes / (1024.0 * 1024.0):0.1} MB{(chosen.IsActive ? " (Active)" : "")}";
            ImGui.SetNextItemWidth(MathF.Min(280f * s, Chrome.CardInnerWidth - 130f * s));
            if (ImGui.BeginCombo("##dm_log_pick", preview))
            {
                for (var i = 0; i < logs.Count; i++)
                {
                    var l = logs[i];
                    var label = $"{l.LastWriteTime:yyyy-MM-dd HH:mm}  ·  {l.SizeBytes / (1024.0 * 1024.0):0.1} MB{(l.IsActive ? " (Active)" : "")}##log_{i}";
                    if (ImGui.Selectable(label, i == this.selectedLogIndex))
                        this.selectedLogIndex = i;
                }
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, 8f * s);
            if (Chrome.NeonButton(this.importingLog ? "Loading...##dm_imp_log" : "Load Fights##dm_imp_log",
                                  Neon.Accent, primary: true, disabled: this.importingLog))
            {
                this.importingLog = true;
                this.importStatus = "Scanning log...";
                var path = chosen.FullPath;
                var me = this.link.LocalName;
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var found = await LogImporter.ImportAsync(path, me).ConfigureAwait(false);
                        var added = this.link.History.Import(found);
                        this.importStatus = found.Count == 0
                            ? "No combat encounters found in that log."
                            : added == 0
                                ? $"All {found.Count} fight(s) already in History."
                                : $"Loaded {added} fight(s) into History.";
                    }
                    catch (Exception ex)
                    {
                        this.importStatus = $"Import failed: {ex.Message}";
                    }
                    finally
                    {
                        this.importingLog = false;
                    }
                });
            }

            if (!string.IsNullOrEmpty(this.importStatus))
            {
                using (Chrome.PushLabelFont())
                    ImGui.TextColored(Neon.Green, this.importStatus);
            }

            ImGui.Spacing();
        }

        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, "Auto-Delete Old Logs (Never touches active log)");

        int[] retChoices = { 0, 14, 30, 60 };
        string[] retLabels = { "Off", "14 Days", "30 Days", "60 Days" };
        for (var i = 0; i < retChoices.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0f, 6f * s);
            var active = this.config.LogRetentionDays == retChoices[i];
            if (Chrome.NeonButton($"{retLabels[i]}##dm_ret_{retChoices[i]}",
                                  active ? Neon.Accent : Neon.Dim, primary: active))
            {
                this.config.LogRetentionDays = retChoices[i];
                this.dirty = true;
            }
        }

        if (this.config.LogRetentionDays > 0)
        {
            var cutoff = DateTime.Now.AddDays(-this.config.LogRetentionDays);
            var eligible = 0;
            foreach (var l in logs)
                if (!l.IsActive && l.LastWriteTime <= cutoff) eligible++;

            ImGui.SameLine(0f, 10f * s);
            var ctrl = ImGui.GetIO().KeyCtrl;
            var canClean = eligible > 0 && ctrl;
            if (Chrome.NeonButton($"Clean Now ({eligible})##dm_prune_now", Neon.Red, primary: canClean, disabled: !canClean))
            {
                var (del, freed) = LogImporter.PruneOldLogs(this.config.LogRetentionDays);
                this.pruneStatus = del > 0
                    ? $"Deleted {del} old log(s), freed {freed / (1024.0 * 1024.0):0.1} MB."
                    : "No logs older than threshold.";
                this.cachedLogs = null;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(eligible > 0 ? "Hold Ctrl to delete logs older than the selected age." : "No logs older than the selected age.");
        }

        if (!string.IsNullOrEmpty(this.pruneStatus))
        {
            using (Chrome.PushLabelFont())
                ImGui.TextColored(Neon.Dim, this.pruneStatus);
        }

        Chrome.EndCard();
    }

    private void DrawInterfaceSection()
    {
        var s = Chrome.Scale;

        Chrome.BeginCard();
        Chrome.SectionLabel("Accent Colour");
        ImGui.Spacing();

        var swatchSize = 28f * s;
        var gap = 8f * s;

        for (var i = 0; i < Neon.Presets.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0f, gap);
            var (name, rgb) = Neon.Presets[i];
            var selected = this.config.UiAccentRgb == rgb;
            if (Chrome.ColorSwatch(SwatchIds[i], rgb, selected, swatchSize))
            {
                this.config.UiAccentRgb = rgb;
                this.dirty = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(name);
        }

        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("UI Scale");
        ImGui.Spacing();

        var displayScale = this.pendingScale ?? this.config.UiScale;
        ImGui.SetNextItemWidth(MathF.Min(260f * s, Chrome.CardInnerWidth));
        if (ImGui.SliderFloat("##dm_uiscale", ref displayScale, 0.70f, 2.00f, "%.2f x"))
            this.pendingScale = displayScale;

        if (ImGui.IsItemDeactivatedAfterEdit() && this.pendingScale is { } committed)
        {
            this.config.UiScale = Math.Clamp(committed, 0.70f, 2.00f);
            this.pendingScale = null;
            this.dirty = true;
        }
        else if (!ImGui.IsItemActive())
        {
            this.pendingScale = null;
        }

        Chrome.EndCard();

        Chrome.BeginCard();
        Chrome.SectionLabel("Parser Dependency");
        ImGui.Spacing();

        var dl = ImGui.GetWindowDrawList();
        var dotPos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var statusCol = this.link.Connected ? Neon.Green : Neon.Amber;
        dl.AddCircleFilled(new Vector2(dotPos.X + 4f * s, dotPos.Y + lineH * 0.5f), 4f * s, Neon.U(statusCol));
        ImGui.SetCursorScreenPos(new Vector2(dotPos.X + 14f * s, dotPos.Y));
        ImGui.TextColored(statusCol, this.link.Connected ? "Connected to IINACT" : (this.link.Trouble ?? "IINACT not detected"));

        ImGui.Spacing();
        var copied = DateTime.UtcNow < this.copiedRepoUntil;
        if (Chrome.NeonButton(copied ? "Copied Repo URL##dm_iface_copy" : "Copy IINACT Repo URL##dm_iface_copy",
                              copied ? Neon.Green : Neon.Accent, primary: false))
        {
            ImGui.SetClipboardText(IinactLink.RepoUrl);
            this.copiedRepoUntil = DateTime.UtcNow.AddSeconds(2.5);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{IinactLink.RepoUrl}\nDalamud Settings -> Experimental -> Custom Plugin Repositories");

        Chrome.EndCard();
    }

    private void PairedSliders(
        float colW, float colGap,
        string labelA, string idA, float valA, float minA, float maxA, string fmtA, Action<float> setA,
        string labelB, string idB, float valB, float minB, float maxB, string fmtB, Action<float> setB,
        string? tipA = null, string? tipB = null)
    {
        var start = ImGui.GetCursorScreenPos();

        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, labelA);
        ImGui.SetNextItemWidth(colW);
        if (ImGui.SliderFloat(idA, ref valA, minA, maxA, fmtA)) setA(valA);
        if (ImGui.IsItemDeactivatedAfterEdit()) this.dirty = true;
        if (!string.IsNullOrEmpty(tipA) && ImGui.IsItemHovered()) ImGui.SetTooltip(tipA);
        var endAY = ImGui.GetCursorScreenPos().Y;

        ImGui.SetCursorScreenPos(new Vector2(start.X + colW + colGap, start.Y));
        using (Chrome.PushLabelFont())
            ImGui.TextColored(Neon.Dim, labelB);
        ImGui.SetCursorScreenPos(new Vector2(start.X + colW + colGap, start.Y + ImGui.GetTextLineHeight() + 4f * Chrome.Scale));
        ImGui.SetNextItemWidth(colW);
        if (ImGui.SliderFloat(idB, ref valB, minB, maxB, fmtB)) setB(valB);
        if (ImGui.IsItemDeactivatedAfterEdit()) this.dirty = true;
        if (!string.IsNullOrEmpty(tipB) && ImGui.IsItemHovered()) ImGui.SetTooltip(tipB);
        var endBY = ImGui.GetCursorScreenPos().Y;

        ImGui.SetCursorScreenPos(new Vector2(start.X, MathF.Max(endAY, endBY)));
    }
}
