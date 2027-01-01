using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Textures;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace DesMeter;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IPartyList Party { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IKeyState Keys { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;

    private const string CommandName = "/desmeter";

    private DateTime nextNameCheck = DateTime.MinValue;
    private DateTime nextBossHpCheck = DateTime.MinValue;
    private DateTime nextHeartbeat = DateTime.MinValue;
    private string lastLogPath = string.Empty;
    private long lastLogOffset;
    private bool sawLogGrowth;
    private int staleCombatTicks;
    private bool wasInCombat;
    private DateTime pendingRdpsAt = DateTime.MinValue;

    internal static Fonts Typeface { get; } = new();

    internal static Configuration? UiConfig { get; private set; }

    private readonly UI.Fonts uiFonts = new();
    private readonly WindowSystem windows = new("DesMeter");
    private readonly Configuration config;
    private readonly IinactLink link;
    private readonly OptionsWindow options;
    private readonly BreakdownWindow breakdown;
    private readonly FightRecorder recorder = new();
    private readonly PvpScoreboardWatcher pvpScoreboard;

    private readonly List<MeterWindow> meters = new();

    public Plugin()
    {
        Probe.Open();
        this.config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        UiConfig = this.config;
        UI.Chrome.Attach(this.uiFonts);
        this.link = new IinactLink();
        this.link.History.Open();
        this.link.History.Record = this.recorder.Save;

        LogReader.LimitBreaks = () => System.Linq.Enumerable.ToHashSet(System.Linq.Enumerable.Select(
            System.Linq.Enumerable.Where(Data.GetExcelSheet<Lumina.Excel.Sheets.Action>(), a => a.ActionCategory.RowId == 9),
            a => a.RowId));

        LogReader.GcdActions = () =>
        {
            var map = new Dictionary<uint, (float CastSec, float RecastSec)>();
            foreach (var a in Data.GetExcelSheet<Lumina.Excel.Sheets.Action>())
            {
                if (a.CooldownGroup == 58 && a.Recast100ms > 0)
                    map[a.RowId] = (a.Cast100ms / 10f, a.Recast100ms / 10f);
                else if (a.AdditionalCooldownGroup == 58)
                    map[a.RowId] = (a.Cast100ms / 10f, 2.5f);
            }
            return map;
        };

        LogReader.ActionDamageKinds = () =>
        {
            var map = new Dictionary<uint, DamageKind>();
            foreach (var a in Data.GetExcelSheet<Lumina.Excel.Sheets.Action>())
            {
                var k = a.AttackType.RowId switch
                {
                    1 or 2 or 3 => DamageKind.Physical,
                    5 => DamageKind.Magical,
                    _ => DamageKind.Unknown,
                };
                if (k != DamageKind.Unknown) map[a.RowId] = k;
            }
            return map;
        };

        ShieldStatus.Source = () => System.Linq.Enumerable.Select(
            Data.GetExcelSheet<Lumina.Excel.Sheets.Status>(),
            s => (s.RowId, s.Name.ExtractText(), s.Description.ExtractText()));
        this.config.Migrate();

        this.options = new OptionsWindow(this.config, this.link, this.meters);
        this.breakdown = new BreakdownWindow(this.config, this.link.History, () => this.link.LocalName);
        this.options.OpenHistory = this.breakdown.ShowHistory;
        this.breakdown.OpenLogImport = this.options.OpenGeneral;
        if (this.config.LogRetentionDays > 0)
        {
            var days = this.config.LogRetentionDays;
            _ = System.Threading.Tasks.Task.Run(() => LogImporter.PruneOldLogs(days));
        }
        this.pvpScoreboard = new PvpScoreboardWatcher(() => this.link.LocalName, board =>
        {
            var snap = this.link.History.ApplyPvpScoreboard(board);
            this.link.HoldPvpSnapshot(snap);
        });

        this.windows.AddWindow(this.options);
        this.windows.AddWindow(this.breakdown);

        foreach (var settings in this.config.Windows) this.Open(settings);

        this.options.AddWindow = this.NewWindow;
        this.options.CloseWindow = this.CloseWindow;

        this.options.Clear = this.ClearEverything;

        Commands.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Show or hide the meter. Subcommands: history, settings.",
        });

        PluginInterface.UiBuilder.Draw += this.DrawAll;
        PluginInterface.UiBuilder.OpenMainUi += this.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += this.ToggleOptions;
        Framework.Update += this.OnUpdate;
        ClientState.TerritoryChanged += this.OnTerritoryChanged;

        this.EnterZone(IntendedUse(ClientState.TerritoryType));
    }

    internal static volatile bool PvpMatch;

    private void EnterZone(uint use)
    {
        PvpMatch = use is 18 or 28 or 37 or 39;
        if (PvpMatch) this.link.ReleasePvpHold();
        this.link.History.Pvp = PvpMatch;
        this.link.History.PvpTitle = PvpTitle(use);
        Teams.Enter(use);
    }

    private static uint IntendedUse(uint territory)
        => Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
               .GetRowOrDefault(territory)?.TerritoryIntendedUse.RowId ?? uint.MaxValue;

    private void OnUpdate(IFramework _)
    {

        if (DateTime.UtcNow >= this.nextNameCheck)
        {
            this.nextNameCheck = DateTime.UtcNow.AddSeconds(1);

            var name = Objects.LocalPlayer?.Name.TextValue;
            if (!string.IsNullOrEmpty(name) && this.link.LocalName != name)
                this.link.LocalName = name;
        }

        this.link.TryConnect();
        this.link.History.Pulse();
        Teams.Scan();
        this.WatchToggleKey();
        var inCombat = Condition[ConditionFlag.InCombat];
        if (!this.wasInCombat && inCombat)
        {
            LiveMistakes.Reset();
            if (this.config.AutoReturnToLive)
                foreach (var m in this.meters) m.ReturnToLive();

            if (this.link.Connected && !this.link.Stalled)
            {
                var reopened = false;
                foreach (var m in this.meters)
                {
                    if (m.Settings.ShowOnCombatStart && !m.IsOpen)
                    {
                        m.IsOpen = true;
                        m.Settings.Visible = true;
                        reopened = true;
                    }
                }
                if (reopened) this.config.Save();
            }
        }
        if (this.wasInCombat && !inCombat)
            this.pendingRdpsAt = DateTime.UtcNow.AddMilliseconds(1500);
        else if (inCombat)
            this.pendingRdpsAt = DateTime.MinValue;
        this.wasInCombat = inCombat;

        if (this.pendingRdpsAt != DateTime.MinValue && DateTime.UtcNow >= this.pendingRdpsAt)
        {
            this.pendingRdpsAt = DateTime.MinValue;
            if (this.link.Current is { } finished)
                LogReader.StampRdpsAsync(finished, this.link.LocalName);
        }

        LiveMistakes.Tick(inCombat, PvpMatch);
        this.recorder.Tick(inCombat, PvpMatch);
        this.CheckIinactHeartbeat(inCombat);
        this.TrackBossHp(inCombat);
        this.NoteTarget();
    }

    private void TrackBossHp(bool inCombat)
    {
        if (!inCombat || PvpMatch) return;
        var now = DateTime.UtcNow;
        if (now < this.nextBossHpCheck) return;
        this.nextBossHpCheck = now.AddSeconds(1);

        IBattleNpc? boss = null;
        uint bestMax = 0;
        var title = this.link.Current?.Title ?? string.Empty;

        foreach (var obj in Objects)
        {
            if (obj is not IBattleNpc npc || npc.MaxHp == 0) continue;
            if (npc.BattleNpcKind is BattleNpcSubKind.NpcPartyMember or BattleNpcSubKind.Pet) continue;
            if (!npc.StatusFlags.HasFlag(StatusFlags.Hostile)) continue;

            if (title.Length > 0 && npc.Name.TextValue.Equals(title, StringComparison.OrdinalIgnoreCase))
            {
                boss = npc;
                break;
            }
            if (npc.MaxHp > bestMax)
            {
                bestMax = npc.MaxHp;
                boss = npc;
            }
        }

        if (boss is not null)
        {
            var pct = boss.CurrentHp == 0 ? 0f : Math.Clamp(boss.CurrentHp * 100f / boss.MaxHp, 0.1f, 100f);
            this.link.History.NoteBossHp(pct, boss.CurrentHp == 0);
        }
    }

    private void NoteTarget()
    {
        if (this.link.FirstTarget.Length > 0) return;
        if (this.link.Current is not { TotalDamage: > 0 }) return;

        if (Targets.Target is { ObjectKind: ObjectKind.BattleNpc } target)
            this.link.FirstTarget = target.Name.TextValue;
    }

    private void CheckIinactHeartbeat(bool inCombat)
    {
        if (!this.link.Connected)
        {
            this.staleCombatTicks = 0;
            return;
        }

        if (!inCombat)
        {
            this.staleCombatTicks = 0;
        }

        var now = DateTime.UtcNow;
        if (now < this.nextHeartbeat) return;
        this.nextHeartbeat = now.AddSeconds(20);

        var (path, offset) = LogAnchor.Current();
        if (string.IsNullOrEmpty(path)) return;

        if (!string.Equals(path, this.lastLogPath, StringComparison.OrdinalIgnoreCase) || offset > this.lastLogOffset)
        {
            if (this.lastLogPath.Length > 0) this.sawLogGrowth = true;
            this.lastLogPath = path;
            this.lastLogOffset = offset;
            this.staleCombatTicks = 0;
            this.link.Stalled = false;
            return;
        }

        if (!inCombat || !this.sawLogGrowth) return;

        this.staleCombatTicks++;
        if (this.staleCombatTicks >= 2 && !this.link.Stalled)
        {
            this.link.Stalled = true;
            Notifications.AddNotification(new Notification
            {
                Title = "DesMeter",
                Content = "IINACT stopped receiving combat data. Reload IINACT or restart the game.",
                Type = NotificationType.Warning,
                InitialDuration = TimeSpan.FromSeconds(8),
            });
            Probe.Line("iinact heartbeat stalled: 0 new log bytes across 40s in combat");
        }
    }

    private static string PvpTitle(uint use) => use switch
    {
        18 => "Frontline",
        28 or 37 => "Crystalline Conflict",
        39 => "Rival Wings",
        _ => "PvP",
    };

    private void OnTerritoryChanged(uint territory)
    {
        var use = IntendedUse(territory);

        this.link.History.TerritoryChanged();
        this.EnterZone(use);

    }

    private void DrawAll()
    {

        TextInput = ImGui.GetIO().WantTextInput;

        Typeface.Tick(ImGui.GetFontSize());
        this.uiFonts.Tick();
        this.windows.Draw();
    }

    private static bool TextInput;
    private DateTime comboLastHeld = DateTime.MinValue;

    private void WatchToggleKey()
    {
        if (this.config.ToggleKey == VirtualKey.NO_KEY || TextInput || GameTypingActive()) return;

        var held = Keys[this.config.ToggleKey]
                && Keys[VirtualKey.CONTROL] == this.config.ToggleCtrl
                && Keys[VirtualKey.MENU] == this.config.ToggleAlt
                && Keys[VirtualKey.SHIFT] == this.config.ToggleShift;

        if (!held) return;

        var now = DateTime.UtcNow;
        var fresh = now - this.comboLastHeld > TimeSpan.FromMilliseconds(300);

        this.comboLastHeld = now;

        if (fresh) this.Toggle();
    }

    private static unsafe byte Battalion(IPlayerCharacter pc)
        => ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)pc.Address)->Battalion;

    private static unsafe bool GameTypingActive()
    {
        var ui = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance()->GetUIModule();
        if (ui == null) return false;

        var atk = ui->GetRaptureAtkModule();
        return atk != null && atk->AtkModule.IsTextInputActive();
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        if (trimmed.StartsWith("history", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("breakdown", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("logs", StringComparison.OrdinalIgnoreCase))
        {
            this.breakdown.ShowHistory();
            return;
        }

        if (trimmed.StartsWith("settings", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("config", StringComparison.OrdinalIgnoreCase))
        {
            this.options.Minimized = false;
            this.options.IsOpen = true;
            return;
        }

        if (trimmed.StartsWith("probe", StringComparison.OrdinalIgnoreCase))
        {
            this.DumpWho();
            return;
        }

        if (args.Trim().StartsWith("perfsniff", StringComparison.OrdinalIgnoreCase))
        {
            this.recorder.Arm();
            Chat.Print("DesMeter: timing the fight recorder for your next fight, into probe.log.");
            return;
        }

        this.Toggle();
    }

    private void DumpWho()
    {
        Probe.Line("── /desmeter probe ─────────────────────────────");
        Probe.Line($"party list: {Party.Length} members");

        for (var i = 0; i < Party.Length; i++)
        {
            var member = Party[i];
            if (member is null) continue;

            Probe.Line($"  party[{i}] \"{member.Name.TextValue}\" entityId={member.EntityId:X} "
                     + $"job={member.ClassJob.RowId} level={member.Level}");
        }

        var seen = 0;

        foreach (var obj in Objects)
        {
            if (obj is not IBattleNpc npc) continue;
            if (seen++ > 40) break;

            Probe.Line($"  npc \"{npc.Name.TextValue}\" kind={npc.ObjectKind} subKind={npc.BattleNpcKind} "
                     + $"ownerId={npc.OwnerId:X} entityId={npc.EntityId:X}");
        }

        var intended = Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
                           .GetRowOrDefault(ClientState.TerritoryType)?.TerritoryIntendedUse.RowId;

        Probe.Line($"pvp={ClientState.IsPvP} territory={ClientState.TerritoryType} intendedUse={intended} "
                 + $"teamsGate={Teams.Active}");

        var players = 0;

        foreach (var obj in Objects)
        {
            if (obj is not IPlayerCharacter pc) continue;
            if (players++ > 80) break;

            var flags = pc.StatusFlags;

            Probe.Line($"  player \"{pc.Name.TextValue}\" battalion={Battalion(pc)} "
                     + $"hostile={flags.HasFlag(StatusFlags.Hostile)} "
                     + $"party={flags.HasFlag(StatusFlags.PartyMember)} "
                     + $"alliance={flags.HasFlag(StatusFlags.AllianceMember)} "
                     + $"job={pc.ClassJob.RowId} self={pc.EntityId == Objects.LocalPlayer?.EntityId}");
        }

        Probe.Line("── end ─────────────────────────────────────────");
        Chat.Print("DesMeter: probe saved.");
    }

    private void Toggle()
    {
        var anyHidden = this.meters.Exists(m =>
            !m.IsOpen || (m.Settings.HideWhenEmpty && !m.HasVisibleContent && !m.ForceShow));
        foreach (var m in this.meters)
        {
            m.IsOpen = anyHidden;
            m.Settings.Visible = anyHidden;
            m.ForceShow = anyHidden;
        }
        this.config.Save();
    }

    private void Open(MeterSettings settings)
    {
        var meter = new MeterWindow(this.link, this.config, this.options, settings) { IsOpen = settings.Visible };

        meter.OpenBreakdown = this.breakdown.Show;
        meter.OpenHistory = this.breakdown.ShowHistory;
        meter.SegmentChanged = (source, overall, segment) =>
        {
            foreach (var other in this.meters)
                if (!ReferenceEquals(other, source)) other.SyncLook(overall, segment);
        };

        meter.Clear = this.ClearEverything;
        this.meters.Add(meter);
        this.windows.AddWindow(meter);
    }

    private void NewWindow()
    {
        if (this.config.Windows.Count >= Configuration.MaxWindows) return;

        var from = this.options.Target
                   ?? (this.config.Windows.Count > 0 ? this.config.Windows[0] : new MeterSettings());

        var settings = from.Copy(this.config.NextWindowId++);

        this.config.Windows.Add(settings);
        this.config.Save();

        this.Open(settings);
        this.options.Target = settings;
    }

    private void CloseWindow(MeterSettings settings)
    {
        var meter = this.meters.Find(m => m.Settings == settings);
        if (meter is null) return;

        this.meters.Remove(meter);
        this.windows.RemoveWindow(meter);

        this.config.Windows.Remove(settings);
        this.config.Save();
    }

    private void ClearEverything()
    {
        this.link.History.Clear();

        this.link.MuteCurrent();

        foreach (var m in this.meters) m.ResetView();
    }

    private void ToggleOptions() => this.options.Toggle();

    public void Dispose()
    {
        Framework.Update -= this.OnUpdate;
        ClientState.TerritoryChanged -= this.OnTerritoryChanged;
        PluginInterface.UiBuilder.Draw -= this.DrawAll;
        PluginInterface.UiBuilder.OpenMainUi -= this.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= this.ToggleOptions;

        this.windows.RemoveAllWindows();
        Commands.RemoveHandler(CommandName);

        this.config.Save();

        TestBars.Active = false;
        this.link.History.Flush();
        this.pvpScoreboard.Dispose();
        this.link.Dispose();
        Typeface.Dispose();
        this.uiFonts.Dispose();
        this.breakdown.Dispose();
        UiConfig = null;
    }
}
