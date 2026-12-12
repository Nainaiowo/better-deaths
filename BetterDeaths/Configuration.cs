using Dalamud.Configuration;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace BetterDeaths;

public enum DeathChatChannel
{
    Echo,
    Say,
    Party,
    Alliance,
    FreeCompany,
    Yell,
    Shout,
    CrossWorldLinkshell1,
    CrossWorldLinkshell2,
    CrossWorldLinkshell3,
    CrossWorldLinkshell4,
    CrossWorldLinkshell5,
    CrossWorldLinkshell6,
    CrossWorldLinkshell7,
    CrossWorldLinkshell8,
    SystemMessage,
}

public sealed record ChatChannelOption(DeathChatChannel Channel, string Label, string Command);

public enum DeathRecapLinkChannel
{
    SystemMessage,
    Echo,
    Notice,
    Urgent,
    ErrorMessage,
    SystemError,
}

public sealed record DeathRecapLinkChannelOption(DeathRecapLinkChannel Channel, string Label);

public enum WidgetDisplayMode
{
    Normal,
    Concise,
}

public enum ReviewDisplayMode
{
    Detailed,
    Focused,
}

public enum LeadUpTimelineOrder
{
    Oldest,
    Newest,
}

public enum ReplayOverlayDockSide
{
    Left,
    Right,
}

public enum ReplayActiveEffectsMode
{
    Mitigations,
    Debuffs,
    Split,
}

public enum DeathRecapPopupVisibilityMode
{
    DutyOnly,
    Always,
}

public enum ClockDisplayMode
{
    TwentyFourHour,
    TwelveHour,
}

[Flags]
public enum DamageMeterDebugTraceCategory
{
    None = 0,
    ActionPackets = 1 << 0,
    StatusChanges = 1 << 1,
    PeriodicTicks = 1 << 2,
    ParsedEvents = 1 << 3,
    EncounterSummary = 1 << 4,
    All = ActionPackets | StatusChanges | PeriodicTicks | ParsedEvents | EncounterSummary,
}


[Serializable]
public sealed partial class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 4;
    public bool AllowFflogsImports { get; set; }
    public string FflogsPublicClientId { get; set; } = string.Empty;

    public bool ApplyWideDefaultWindowSizeOnNextOpen { get; set; }

    public float MainWindowBackgroundOpacity { get; set; } = 0.85f;

    public bool ShowScrollbars { get; set; }

    public bool GoofyMode { get; set; }

    public bool HasSeenInGameGuide { get; set; }

    public BetterDeathsTheme Theme { get; set; } = BetterDeathsTheme.Classic;

    public bool AnimateStyleThemes { get; set; }

    public float StyleThemeEffectStrength { get; set; } = 0.55f;

    public int ThemeIdentityVersion { get; set; }

    public string ThemeKey { get; set; } = string.Empty;

    public CustomThemeConfiguration CustomTheme { get; set; } = new();

    public bool HasChangedTheme { get; set; }

    public List<BetterDeathsTheme> SeenNewThemeBadges { get; set; } = [];

    public bool ShowCurrentPullWidget { get; set; }

    public float CurrentPullWidgetBackgroundOpacity { get; set; } = 1.0f;

    public float WidgetIconSize { get; set; } = 20.0f;

    public WidgetDisplayMode WidgetDisplayMode { get; set; } = WidgetDisplayMode.Normal;

    public ReviewDisplayMode ReviewDisplayMode { get; set; } = ReviewDisplayMode.Focused;

    public LeadUpTimelineOrder LeadUpTimelineOrder { get; set; } = LeadUpTimelineOrder.Newest;

    public int LeadUpHistorySeconds { get; set; } = LeadUpTimingPolicy.DefaultDisplaySeconds;

    public bool RemoveChatBranding { get; set; }

    public bool PostDeathRecapLinksOnDeath { get; set; }

    public DeathRecapLinkChannel DeathRecapLinkChannel { get; set; } = DeathRecapLinkChannel.SystemMessage;

    public bool RedactPlayerNames { get; set; }

    public bool ShowDeathRecapPopup { get; set; } = true;

    public bool KeepDeathRecapPopupVisible { get; set; }

    public DeathRecapPopupVisibilityMode DeathRecapPopupVisibilityMode { get; set; } = DeathRecapPopupVisibilityMode.DutyOnly;

    // Legacy setting name kept so older configs can migrate the saved value to MainWindowBackgroundOpacity.
    public float DeathRecapPopupBackgroundOpacity { get; set; } = 0.85f;

    public bool HasDeathRecapPopupPosition { get; set; }

    public float DeathRecapPopupPositionX { get; set; }

    public float DeathRecapPopupPositionY { get; set; }

    public bool CapturePartyDeaths { get; set; } = true;

    public bool CaptureOtherDeaths { get; set; }

    public ClockDisplayMode ClockDisplayMode { get; set; } = ClockDisplayMode.TwentyFourHour;

    public bool PullBrowserCollapsed { get; set; } = true;

    public bool ReplayPullBrowserCollapsed { get; set; }

    public bool AnalyzerPullBrowserCollapsed { get; set; }

    public float PullBrowserWidth { get; set; } = 300.0f;

    public float ReviewTimelineWidth { get; set; }

    public float StackedPullBrowserHeight { get; set; }

    public float StackedCollapsedPullBrowserHeight { get; set; }

    public float StackedTimelineHeight { get; set; }

    public float DeathTimelineLeadUpHeight { get; set; }

    public bool ShowLeadUpTimelineMitigationTimers { get; set; } = true;

    public bool ShowLeadUpTimelineHealingEvents { get; set; } = true;

    public bool ShowReplayTrails { get; set; } = true;

    public bool ShowReplayPlayerNames { get; set; }

    public bool ShowReplayPlayerJobs { get; set; } = true;

    internal const float DefaultReplayCanvasSide = 470.0f;

    public float ReplayCanvasSide { get; set; } = DefaultReplayCanvasSide;

    public float WtfDigAnalyzerMapSide { get; set; }

    public bool ShowDamageMeterWidget { get; set; }
    public bool HideDamageMeterOutsideCombat { get; set; }
    public StatusInfoSettings StatusInfo { get; set; } = new();
    public bool ShowGcdTimeline { get; set; }
    public bool ShowGcdHistoryStrip { get; set; }
    public bool GcdHistoryLocked { get; set; }
    public float? GcdHistoryX { get; set; }
    public float? GcdHistoryY { get; set; }
    public float GcdHistoryWidth { get; set; } = 540;
    public int GcdHistoryIconSize { get; set; } = 36;
    public int GcdHistoryWeaveSize { get; set; } = 24;
    public int GcdHistoryBreakSeconds { get; set; } = 5;
    public int GcdBackgroundTransparency { get; set; } = 35;
    public int GcdPetIndicatorOpacity { get; set => field = value == 100 ? 100 : 85; } = 85;
    public bool GcdLocked { get; set; }
    public float? GcdHudX { get; set; }
    public float? GcdHudY { get; set; }
    public float GcdHudWidth { get; set; } = 540;
    public int GcdHistorySeconds { get; set; } = 5;
    public int GcdIconSize { get; set; } = 40;

    public bool ShowPartyFoodStatus { get; set; }

    public bool PartyFoodShowOutsideInstances { get; set; }

    public float? PartyFoodStatusIconSize { get; set; }

    public float PartyFoodStatusIconOffsetX { get; set; }

    public float PartyFoodStatusIconOffsetY { get; set; }

    public int PartyFoodWarningMinutes { get; set; } = 10;

    public bool PartyFoodWarningsOnly { get; set; }

    public bool PartyFoodTintPartyPlate { get; set; }

    public float PartyFoodPlateTintOpacity { get; set; } = 0.10f;

    public float PartyFoodPlateTintHeight { get; set; } = 0.65f;

    public float PartyFoodPlateTintOffsetY { get; set; }

    // Missing in older configurations: inherit the previously shared opacity once on load.
    public float? DamageMeterWidgetBackgroundOpacity { get; set; }

    public float DamageMeterWidgetIconSize { get; set; } = 20.0f;

    public WidgetDisplayMode DamageMeterWidgetDisplayMode { get; set; } = WidgetDisplayMode.Normal;

    public bool DamageMeterBrowserCollapsed { get; set; }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<DamageMeterColumn> DamageMeterColumns { get; set; } = DamageMeterColumnPolicy.CreateDefault();

    public ReplayOverlayDockSide ReplayMitigationOverlayDockSide { get; set; } = ReplayOverlayDockSide.Right;

    public float ReplayMitigationOverlayOffsetY { get; set; } = 48.0f;

    public float ReplayMitigationOverlayWidth { get; set; }

    public float ReplayMitigationOverlayHeight { get; set; } = 156.0f;

    public ReplayActiveEffectsMode ReplayActiveEffectsDisplayMode { get; set; } = ReplayActiveEffectsMode.Mitigations;

    public float ReplayActiveEffectsSplitRatio { get; set; } = 0.5f;

    public float ReplayPartyHpPanelWidth { get; set; }

    public float ReplayPartyHpPanelHeight { get; set; }

    public bool UseCustomPullGroupColors { get; set; }

    public List<ThemeColorValue> PullGroupColors { get; set; } = [];

    public string ActiveDutyInstancePullGroupId { get; set; } = string.Empty;

    public int ActiveDutyInstancePullGroupColorIndex { get; set; } = -1;

    public uint ActiveDutyInstancePullGroupTerritoryId { get; set; }

    public DateTime ActiveDutyInstancePullGroupClearedAtUtc { get; set; } = DateTime.MinValue;

    public bool ShowDebugTab { get; set; }

    public bool DebugLogEnabled { get; set; }
    public bool DebugProfilePartyCooldowns { get; set; }

    public bool DebugSaveToFileEnabled { get; set; } = true;

    public bool DebugDamageMeterTraceEnabled { get; set; }
    public bool PeriodicEvidenceEnabled { get; set; }

    public DamageMeterDebugTraceCategory DebugDamageMeterTraceCategories { get; set; } =
        DamageMeterDebugTraceCategory.All;

    public bool DebugDamageMeterEncounterExportEnabled { get; set; }

    public string LastAnnouncedUpdateNoticeKey { get; set; } = string.Empty;

    public string LastRecordedPluginVersion { get; set; } = string.Empty;

    public string LastSeenChangelogVersion { get; set; } = string.Empty;

    public bool PuniRepositoryMigrationComplete { get; set; }

    public DeathChatChannel DeathChatChannel { get; set; } = DeathChatChannel.Party;

    public int RecentEventSeconds { get; set; } = 20;

    public int DeathCauseSeconds { get; set; } = 15;

    public int MaxRecordedPulls { get; set; } = 20;

    public float ActionIconSize { get; set; } = 24.0f;

    public float StatusIconSize { get; set; } = 24.0f;

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
