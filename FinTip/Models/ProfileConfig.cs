using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace FinTip.Models
{
    [DataContract]
    public sealed class DeadZoneSettings
    {
        /// <summary>Width of left/right/top/bottom edge zones as fraction of pad dimension (default 0.09 = 9%).</summary>
        [DataMember(Order = 1)]
        public double EdgeWidthRatio { get; set; }

        /// <summary>Corner zone size along X and Y from each corner (default 0.16 = 16%).</summary>
        [DataMember(Order = 2)]
        public double CornerZoneRatio { get; set; }

        /// <summary>Inset zone margin excluded from edge starts when ActiveAreaMode == InsetZone (default 0.18).</summary>
        [DataMember(Order = 3)]
        public double InsetMarginRatio { get; set; }

        /// <summary>Minimum finger dwell time (ms) before committing an edge slide if velocity is low.</summary>
        [DataMember(Order = 4)]
        public int DwellThresholdMs { get; set; }

        /// <summary>Minimum normalized travel along edge axis to lock an edge slide (default 0.025).</summary>
        [DataMember(Order = 5)]
        public double SlideActivationTravel { get; set; }

        /// <summary>Required ratio of along-edge movement vs perpendicular drift to engage edge lock.</summary>
        [DataMember(Order = 6)]
        public double AxisLockRatio { get; set; }

        /// <summary>Maximum normalized contact width/height before treating contact as palm/thumb (default 0.28).</summary>
        [DataMember(Order = 7)]
        public double MaxPalmContactSize { get; set; }

        /// <summary>Double-tap max interval (ms) for corner double-tap recognition.</summary>
        [DataMember(Order = 8)]
        public int DoubleTapWindowMs { get; set; }

        /// <summary>Long-press hold threshold (ms) for corner long-press recognition.</summary>
        [DataMember(Order = 9)]
        public int LongPressHoldMs { get; set; }

        /// <summary>Maximum normalized drift allowed during a stationary corner tap/long-press.</summary>
        [DataMember(Order = 10)]
        public double CornerMaxJitter { get; set; }

        public DeadZoneSettings()
        {
            EdgeWidthRatio = 0.045;
            CornerZoneRatio = 0.10;
            InsetMarginRatio = 0.18;
            DwellThresholdMs = 45;
            SlideActivationTravel = 0.045;
            AxisLockRatio = 2.2;
            MaxPalmContactSize = 0.28;
            DoubleTapWindowMs = 320;
            LongPressHoldMs = 460;
            CornerMaxJitter = 0.045;
        }

        public DeadZoneSettings Clone()
        {
            var c = new DeadZoneSettings();
            c.EdgeWidthRatio = EdgeWidthRatio;
            c.CornerZoneRatio = CornerZoneRatio;
            c.InsetMarginRatio = InsetMarginRatio;
            c.DwellThresholdMs = DwellThresholdMs;
            c.SlideActivationTravel = SlideActivationTravel;
            c.AxisLockRatio = AxisLockRatio;
            c.MaxPalmContactSize = MaxPalmContactSize;
            c.DoubleTapWindowMs = DoubleTapWindowMs;
            c.LongPressHoldMs = LongPressHoldMs;
            c.CornerMaxJitter = CornerMaxJitter;
            return c;
        }
    }

    [DataContract]
    public sealed class ThemeSettings
    {
        [DataMember(Order = 1)]
        public string AccentHex { get; set; }

        [DataMember(Order = 2)]
        public bool AutoMatchWindowsAccent { get; set; }

        [DataMember(Order = 3)]
        public bool AutoDimInDarkMode { get; set; }

        [DataMember(Order = 4)]
        public double GlowOpacity { get; set; }

        [DataMember(Order = 5)]
        public double GlowThicknessPx { get; set; }

        [DataMember(Order = 6)]
        public bool ShowEdgeGlow { get; set; }

        [DataMember(Order = 7)]
        public bool ShowCornerRipples { get; set; }

        public ThemeSettings()
        {
            AccentHex = "#38BDF8";
            AutoMatchWindowsAccent = false;
            AutoDimInDarkMode = true;
            GlowOpacity = 0.85;
            GlowThicknessPx = 6.0;
            ShowEdgeGlow = true;
            ShowCornerRipples = true;
        }

        public ThemeSettings Clone()
        {
            var c = new ThemeSettings();
            c.AccentHex = AccentHex;
            c.AutoMatchWindowsAccent = AutoMatchWindowsAccent;
            c.AutoDimInDarkMode = AutoDimInDarkMode;
            c.GlowOpacity = GlowOpacity;
            c.GlowThicknessPx = GlowThicknessPx;
            c.ShowEdgeGlow = ShowEdgeGlow;
            c.ShowCornerRipples = ShowCornerRipples;
            return c;
        }
    }

    [DataContract]
    public sealed class AppProfile
    {
        [DataMember(Order = 1)]
        public string Id { get; set; }

        [DataMember(Order = 2)]
        public string Name { get; set; }

        /// <summary>Comma-separated executable names without extension (e.g. "figma,blender,code"). Empty for Default profile.</summary>
        [DataMember(Order = 3)]
        public string ProcessPatterns { get; set; }

        [DataMember(Order = 4)]
        public bool DisableAllGestures { get; set; }

        [DataMember(Order = 5)]
        public bool DisableWhenFullscreen { get; set; }

        [DataMember(Order = 6)]
        public EdgeAction RightEdgeAction { get; set; }

        [DataMember(Order = 7)]
        public EdgeAction LeftEdgeAction { get; set; }

        [DataMember(Order = 8)]
        public EdgeAction TopEdgeAction { get; set; }

        [DataMember(Order = 9)]
        public EdgeAction BottomEdgeAction { get; set; }

        [DataMember(Order = 10)]
        public bool SwapLeftRightSides { get; set; }

        [DataMember(Order = 11)]
        public ActiveAreaMode ActiveArea { get; set; }

        [DataMember(Order = 12)]
        public RequiredModifierMode RequiredModifier { get; set; }

        [DataMember(Order = 13)]
        public bool HoldPointerWhileSliding { get; set; }

        [DataMember(Order = 14)]
        public bool VisuallyHidePointerWhileHolding { get; set; }

        [DataMember(Order = 15)]
        public bool SnapToFivePercent { get; set; }

        [DataMember(Order = 16)]
        public bool PreciseSliding { get; set; }

        [DataMember(Order = 17)]
        public bool ShowPercentageHud { get; set; }

        [DataMember(Order = 18)]
        public bool MonitorBrightnessFollowsPointer { get; set; }

        [DataMember(Order = 19)]
        public bool BottomEdgeSlideToSeek { get; set; }

        [DataMember(Order = 20)]
        public bool BottomEdgeReverseDirection { get; set; }

        [DataMember(Order = 21)]
        public CornerGestureMap TopLeftCorner { get; set; }

        [DataMember(Order = 22)]
        public CornerGestureMap TopRightCorner { get; set; }

        [DataMember(Order = 23)]
        public CornerGestureMap BottomLeftCorner { get; set; }

        [DataMember(Order = 24)]
        public CornerGestureMap BottomRightCorner { get; set; }

        public AppProfile()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "Default";
            ProcessPatterns = string.Empty;
            RightEdgeAction = EdgeAction.Volume;
            LeftEdgeAction = EdgeAction.Brightness;
            TopEdgeAction = EdgeAction.KeyboardBacklight;
            BottomEdgeAction = EdgeAction.MediaStrip;
            SwapLeftRightSides = false;
            ActiveArea = ActiveAreaMode.WholeEdge;
            RequiredModifier = RequiredModifierMode.None;
            HoldPointerWhileSliding = true;
            VisuallyHidePointerWhileHolding = false;
            SnapToFivePercent = false;
            PreciseSliding = false;
            ShowPercentageHud = true;
            MonitorBrightnessFollowsPointer = true;
            BottomEdgeSlideToSeek = true;
            BottomEdgeReverseDirection = false;
            TopLeftCorner = new CornerGestureMap();
            TopRightCorner = new CornerGestureMap();
            BottomLeftCorner = new CornerGestureMap();
            BottomRightCorner = new CornerGestureMap();
        }

        public static AppProfile CreateDefault()
        {
            var p = new AppProfile();
            p.Id = "default";
            p.Name = "Default (Global)";

            p.TopLeftCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.ToggleDoNotDisturb, "", "Toggle Focus / DND");
            p.TopRightCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.MuteToggle, "", "Mute / Unmute");
            p.BottomLeftCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.MediaPlayPause, "", "Play / Pause");
            p.BottomRightCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.LockScreen, "", "Lock Screen");
            return p;
        }

        public EdgeAction GetEffectiveEdgeAction(PadEdge edge)
        {
            switch (edge)
            {
                case PadEdge.Left:
                    return SwapLeftRightSides ? RightEdgeAction : LeftEdgeAction;
                case PadEdge.Right:
                    return SwapLeftRightSides ? LeftEdgeAction : RightEdgeAction;
                case PadEdge.Top:
                    return TopEdgeAction;
                case PadEdge.Bottom:
                    return BottomEdgeAction;
                default:
                    return EdgeAction.None;
            }
        }

        public CornerGestureMap GetCornerMap(PadCorner corner)
        {
            switch (corner)
            {
                case PadCorner.TopLeft: return TopLeftCorner;
                case PadCorner.TopRight: return TopRightCorner;
                case PadCorner.BottomLeft: return BottomLeftCorner;
                case PadCorner.BottomRight: return BottomRightCorner;
                default: return null;
            }
        }

        public AppProfile Clone()
        {
            var c = new AppProfile();
            c.Id = Id;
            c.Name = Name;
            c.ProcessPatterns = ProcessPatterns;
            c.DisableAllGestures = DisableAllGestures;
            c.DisableWhenFullscreen = DisableWhenFullscreen;
            c.RightEdgeAction = RightEdgeAction;
            c.LeftEdgeAction = LeftEdgeAction;
            c.TopEdgeAction = TopEdgeAction;
            c.BottomEdgeAction = BottomEdgeAction;
            c.SwapLeftRightSides = SwapLeftRightSides;
            c.ActiveArea = ActiveArea;
            c.RequiredModifier = RequiredModifier;
            c.HoldPointerWhileSliding = HoldPointerWhileSliding;
            c.VisuallyHidePointerWhileHolding = VisuallyHidePointerWhileHolding;
            c.SnapToFivePercent = SnapToFivePercent;
            c.PreciseSliding = PreciseSliding;
            c.ShowPercentageHud = ShowPercentageHud;
            c.MonitorBrightnessFollowsPointer = MonitorBrightnessFollowsPointer;
            c.BottomEdgeSlideToSeek = BottomEdgeSlideToSeek;
            c.BottomEdgeReverseDirection = BottomEdgeReverseDirection;
            c.TopLeftCorner = TopLeftCorner != null ? TopLeftCorner.Clone() : new CornerGestureMap();
            c.TopRightCorner = TopRightCorner != null ? TopRightCorner.Clone() : new CornerGestureMap();
            c.BottomLeftCorner = BottomLeftCorner != null ? BottomLeftCorner.Clone() : new CornerGestureMap();
            c.BottomRightCorner = BottomRightCorner != null ? BottomRightCorner.Clone() : new CornerGestureMap();
            return c;
        }
    }

    [DataContract]
    public sealed class FinTipConfig
    {
        [DataMember(Order = 1)]
        public int ConfigVersion { get; set; }

        [DataMember(Order = 2)]
        public bool LaunchAtStartup { get; set; }

        [DataMember(Order = 3)]
        public bool AutoSwitchAppProfiles { get; set; }

        [DataMember(Order = 4)]
        public bool DisableInFullscreenApps { get; set; }

        [DataMember(Order = 5)]
        public string ActiveManualProfileId { get; set; }

        [DataMember(Order = 6)]
        public HapticDetentMode HapticDetents { get; set; }

        [DataMember(Order = 7)]
        public bool EnableSubtleAudioTickFallback { get; set; }

        [DataMember(Order = 8)]
        public double NormalSensitivity { get; set; }

        [DataMember(Order = 9)]
        public double PreciseSensitivity { get; set; }

        [DataMember(Order = 10)]
        public DeadZoneSettings DeadZones { get; set; }

        [DataMember(Order = 11)]
        public ThemeSettings Theme { get; set; }

        [DataMember(Order = 12)]
        public List<AppProfile> Profiles { get; set; }

        public FinTipConfig()
        {
            ConfigVersion = 3;
            LaunchAtStartup = false;
            AutoSwitchAppProfiles = true;
            DisableInFullscreenApps = false;
            ActiveManualProfileId = "default";
            HapticDetents = HapticDetentMode.QuartersAndEnds;
            EnableSubtleAudioTickFallback = false;
            NormalSensitivity = 1.30;
            PreciseSensitivity = 0.50;
            DeadZones = new DeadZoneSettings();
            Theme = new ThemeSettings();
            Profiles = new List<AppProfile>();
        }

        public static FinTipConfig CreateDefault()
        {
            var cfg = new FinTipConfig();
            cfg.Profiles.Add(AppProfile.CreateDefault());

            var creative = AppProfile.CreateDefault();
            creative.Id = "creative-disabled";
            creative.Name = "Creative / CAD (Paused)";
            creative.ProcessPatterns = "figma,blender,photoshop,illustrator";
            creative.DisableAllGestures = true;
            cfg.Profiles.Add(creative);

            var media = AppProfile.CreateDefault();
            media.Id = "media-fullscreen";
            media.Name = "Media & Video Players";
            media.ProcessPatterns = "vlc,mpv,potplayermini64,spotify";
            media.ActiveArea = ActiveAreaMode.InsetZone;
            media.BottomEdgeSlideToSeek = true;
            cfg.Profiles.Add(media);

            return cfg;
        }
    }
}
