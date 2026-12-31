using System;
using System.Numerics;

namespace DesMeter;

internal enum Metric
{
    Damage,
    Healing,

    DamageTaken,

    HealingTaken,

    Rdps,

    Overhealing,
}

[Serializable]
internal sealed class MeterSettings
{

    public int Id { get; set; }

    public Metric Metric { get; set; }

    public float FontScale { get; set; } = 0.9f;

    public float RowHeight { get; set; }

    public float RowSpacing { get; set; } = 1f;

    public float HeaderClearance { get; set; } = 2f;

    public Vector4 Background { get; set; } = new(0.05f, 0.06f, 0.09f, 0.78f);

    public float HeaderAlpha { get; set; } = 0.78f;

    public bool GrowUpward { get; set; }

    public bool Locked { get; set; }

    public bool SmoothBars { get; set; } = true;

    public bool ShowLimitBreak { get; set; }

    public bool CountLimitBreak { get; set; } = true;

    public bool PvpWholeMatch { get; set; } = true;

    public bool Visible { get; set; } = true;

    public bool HideWhenEmpty { get; set; }

    public bool ShowOnCombatStart { get; set; }

    public bool AutoHideHeaderButtons { get; set; }

    public bool CloseNeedsCtrl { get; set; }

    public bool ClickThroughInCombat { get; set; }

    public bool HideOutOfCombat { get; set; }

    public bool HideOutsideDuty { get; set; }

    public bool Collapsed { get; set; }

    public float ExpandedHeight { get; set; }

    internal MeterSettings Copy(int id) => new()
    {
        Id = id,
        Metric = this.Metric,
        FontScale = this.FontScale,
        RowHeight = this.RowHeight,
        RowSpacing = this.RowSpacing,
        HeaderClearance = this.HeaderClearance,
        Background = this.Background,
        HeaderAlpha = this.HeaderAlpha,
        GrowUpward = this.GrowUpward,
        SmoothBars = this.SmoothBars,
        ShowLimitBreak = this.ShowLimitBreak,
        CountLimitBreak = this.CountLimitBreak,
        PvpWholeMatch = this.PvpWholeMatch,
        Visible = true,
        HideWhenEmpty = this.HideWhenEmpty,
        ShowOnCombatStart = this.ShowOnCombatStart,
        AutoHideHeaderButtons = this.AutoHideHeaderButtons,
        CloseNeedsCtrl = this.CloseNeedsCtrl,
        ClickThroughInCombat = this.ClickThroughInCombat,
        HideOutOfCombat = this.HideOutOfCombat,
        HideOutsideDuty = this.HideOutsideDuty,

        Locked = false,
    };

    internal void CopyStyleFrom(MeterSettings src)
    {
        this.FontScale = src.FontScale;
        this.RowHeight = src.RowHeight;
        this.RowSpacing = src.RowSpacing;
        this.HeaderClearance = src.HeaderClearance;
        this.Background = src.Background;
        this.HeaderAlpha = src.HeaderAlpha;
        this.GrowUpward = src.GrowUpward;
        this.SmoothBars = src.SmoothBars;
        this.ShowLimitBreak = src.ShowLimitBreak;
        this.CountLimitBreak = src.CountLimitBreak;
        this.PvpWholeMatch = src.PvpWholeMatch;
        this.HideWhenEmpty = src.HideWhenEmpty;
        this.ShowOnCombatStart = src.ShowOnCombatStart;
        this.AutoHideHeaderButtons = src.AutoHideHeaderButtons;
        this.CloseNeedsCtrl = src.CloseNeedsCtrl;
        this.ClickThroughInCombat = src.ClickThroughInCombat;
        this.HideOutOfCombat = src.HideOutOfCombat;
        this.HideOutsideDuty = src.HideOutsideDuty;
    }
}
