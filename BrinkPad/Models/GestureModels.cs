using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace BrinkPad.Models
{
    public enum PadEdge
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 3,
        Bottom = 4
    }

    public enum PadCorner
    {
        None = 0,
        TopLeft = 1,
        TopRight = 2,
        BottomLeft = 3,
        BottomRight = 4
    }

    public enum EdgeAction
    {
        None = 0,
        Volume = 1,
        Brightness = 2,
        KeyboardBacklight = 3,
        MediaStrip = 4,
        ScrollVertical = 5
    }

    public enum ActiveAreaMode
    {
        WholeEdge = 0,
        InsetZone = 1
    }

    public enum CornerGestureType
    {
        SingleTap = 0,
        DoubleTap = 1,
        LongPress = 2
    }

    public enum ShortcutActionType
    {
        None = 0,
        MuteToggle = 1,
        MediaPlayPause = 2,
        MediaNextTrack = 3,
        MediaPrevTrack = 4,
        LockScreen = 5,
        ToggleDoNotDisturb = 6,
        LaunchApp = 7,
        RunShellCommand = 8,
        OpenUrlScheme = 9,
        SendKeyCombo = 10
    }

    public enum RequiredModifierMode
    {
        None = 0,
        CtrlOrAlt = 1,
        CtrlOnly = 2,
        AltOnly = 3,
        ShiftOnly = 4,
        WinOnly = 5
    }

    public enum HapticDetentMode
    {
        Off = 0,
        QuartersAndEnds = 1, // 0%, 25%, 50%, 75%, 100%
        EveryFivePercent = 2
    }

    public enum PauseMode
    {
        Active = 0,
        Timed = 1,
        UntilWake = 2,
        Indefinite = 3
    }

    [DataContract]
    public sealed class CornerActionBinding
    {
        [DataMember(Order = 1)]
        public ShortcutActionType ActionType { get; set; }

        [DataMember(Order = 2)]
        public string Argument { get; set; }

        [DataMember(Order = 3)]
        public string Label { get; set; }

        public CornerActionBinding()
        {
            ActionType = ShortcutActionType.None;
            Argument = string.Empty;
            Label = string.Empty;
        }

        public CornerActionBinding(ShortcutActionType actionType, string argument, string label)
        {
            ActionType = actionType;
            Argument = argument ?? string.Empty;
            Label = label ?? string.Empty;
        }

        public CornerActionBinding Clone()
        {
            return new CornerActionBinding(ActionType, Argument, Label);
        }
    }

    [DataContract]
    public sealed class CornerGestureMap
    {
        [DataMember(Order = 1)]
        public CornerActionBinding SingleTap { get; set; }

        [DataMember(Order = 2)]
        public CornerActionBinding DoubleTap { get; set; }

        [DataMember(Order = 3)]
        public CornerActionBinding LongPress { get; set; }

        public CornerGestureMap()
        {
            SingleTap = new CornerActionBinding();
            DoubleTap = new CornerActionBinding();
            LongPress = new CornerActionBinding();
        }

        public CornerActionBinding GetBinding(CornerGestureType type)
        {
            switch (type)
            {
                case CornerGestureType.SingleTap: return SingleTap;
                case CornerGestureType.DoubleTap: return DoubleTap;
                case CornerGestureType.LongPress: return LongPress;
                default: return SingleTap;
            }
        }

        public void SetBinding(CornerGestureType type, CornerActionBinding binding)
        {
            var copy = binding == null ? new CornerActionBinding() : binding.Clone();
            switch (type)
            {
                case CornerGestureType.SingleTap: SingleTap = copy; break;
                case CornerGestureType.DoubleTap: DoubleTap = copy; break;
                case CornerGestureType.LongPress: LongPress = copy; break;
            }
        }

        public CornerGestureMap Clone()
        {
            var clone = new CornerGestureMap();
            clone.SingleTap = SingleTap != null ? SingleTap.Clone() : new CornerActionBinding();
            clone.DoubleTap = DoubleTap != null ? DoubleTap.Clone() : new CornerActionBinding();
            clone.LongPress = LongPress != null ? LongPress.Clone() : new CornerActionBinding();
            return clone;
        }
    }

    public sealed class TouchContact
    {
        public uint ContactId { get; set; }
        public bool TipDown { get; set; }
        public bool Confidence { get; set; }
        /// <summary>Normalized horizontal position [0.0 (left) .. 1.0 (right)].</summary>
        public double X { get; set; }
        /// <summary>Normalized vertical position [0.0 (top) .. 1.0 (bottom)].</summary>
        public double Y { get; set; }
        /// <summary>Optional normalized contact width [0..1] if reported by touchpad HID.</summary>
        public double Width { get; set; }
        /// <summary>Optional normalized contact height [0..1] if reported by touchpad HID.</summary>
        public double Height { get; set; }
    }

    public sealed class TouchFrame
    {
        public long TimestampMs { get; set; }
        public int ReportedContactCount { get; set; }
        public IList<TouchContact> Contacts { get; set; }
        public bool IsSimulated { get; set; }

        public TouchFrame()
        {
            Contacts = new List<TouchContact>();
        }
    }

    public sealed class EdgeSlideDeltaEventArgs : EventArgs
    {
        public PadEdge Edge { get; set; }
        public EdgeAction Action { get; set; }
        /// <summary>Normalized finger position along the edge [0..1] (bottom->top for vertical, left->right for horizontal).</summary>
        public double NormalizedEdgePosition { get; set; }
        /// <summary>Signed change requested in [0..1] percentage space (e.g. +0.05 = +5%).</summary>
        public double DeltaNormalized { get; set; }
        public bool SnapToFivePercent { get; set; }
        public bool ReverseMediaDirection { get; set; }
        public bool IsInitialFrame { get; set; }
    }

    public sealed class EdgeSlideEndedEventArgs : EventArgs
    {
        public PadEdge Edge { get; set; }
        public EdgeAction Action { get; set; }
        /// <summary>Net swipe displacement along the edge [-1..+1].</summary>
        public double NetDisplacement { get; set; }
        public long DurationMs { get; set; }
        public bool WasQuickSwipe { get; set; }
        public bool ReverseMediaDirection { get; set; }
    }

    public sealed class CornerTriggeredEventArgs : EventArgs
    {
        public PadCorner Corner { get; set; }
        public CornerGestureType GestureType { get; set; }
        public CornerActionBinding Binding { get; set; }
    }

    public sealed class TouchStateSnapshot
    {
        public bool HasActiveTouch { get; set; }
        public int ContactCount { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public bool Confidence { get; set; }
        public PadEdge ActiveEdge { get; set; }
        public PadCorner CandidateCorner { get; set; }
        public string StatusText { get; set; }
        public bool PointerHeld { get; set; }
    }

    public sealed class HardwareCapabilities
    {
        public bool TouchpadDetected { get; set; }
        public string TouchpadDeviceName { get; set; }
        public int MaxContacts { get; set; }
        public int LogicalMaxX { get; set; }
        public int LogicalMaxY { get; set; }
        public bool HasWidthHeight { get; set; }
        public bool HasConfidenceFlag { get; set; }

        public bool VolumeAvailable { get; set; }
        public bool InternalBrightnessAvailable { get; set; }
        public int ExternalDdcMonitorCount { get; set; }
        public bool KeyboardBacklightAvailable { get; set; }
        public string KeyboardBacklightBackend { get; set; }
        public bool HardwareHapticsAvailable { get; set; }
        public string HapticsBackend { get; set; }
        public bool IsElevated { get; set; }
        public string ActiveDisplayName { get; set; }
        public string ActiveDisplayBackend { get; set; }
    }

    /// <summary>
    /// Pure relative media timeline calculation for bottom-edge scrubbing from the
    /// current playback position (never resetting to 00:00 or track end).
    /// </summary>
    public static class MediaTimelineMath
    {
        public static TimeSpan ComputeCurrentTrackPosition(
            TimeSpan startTime,
            TimeSpan endTime,
            TimeSpan reportedPosition,
            DateTimeOffset lastUpdatedUtc,
            DateTimeOffset nowUtc,
            bool isPlaying)
        {
            TimeSpan duration = endTime - startTime;
            if (duration <= TimeSpan.Zero) return TimeSpan.Zero;

            TimeSpan pos = reportedPosition - startTime;
            if (isPlaying && lastUpdatedUtc != DateTimeOffset.MinValue && nowUtc > lastUpdatedUtc)
            {
                TimeSpan elapsed = nowUtc - lastUpdatedUtc;
                if (elapsed > TimeSpan.Zero && elapsed <= duration)
                {
                    pos += elapsed;
                }
            }

            if (pos < TimeSpan.Zero) return TimeSpan.Zero;
            if (pos > duration) return duration;
            return pos;
        }

        public static TimeSpan ApplyTenSecondStep(TimeSpan currentPosition, TimeSpan duration, int stepDirection)
        {
            TimeSpan step = TimeSpan.FromSeconds(stepDirection >= 0 ? 10.0 : -10.0);
            TimeSpan next = currentPosition + step;
            if (next < TimeSpan.Zero) return TimeSpan.Zero;
            if (duration > TimeSpan.Zero && next > duration) return duration;
            return next;
        }

        public static TimeSpan ApplyRelativeScrubDelta(TimeSpan currentPosition, TimeSpan duration, double effectiveDeltaNormalized)
        {
            if (duration <= TimeSpan.Zero) return TimeSpan.Zero;
            double secondsPerFullEdge = Math.Min(Math.Max(20.0, duration.TotalSeconds * 0.25), 90.0);
            TimeSpan next = currentPosition + TimeSpan.FromSeconds(secondsPerFullEdge * effectiveDeltaNormalized);
            if (next < TimeSpan.Zero) return TimeSpan.Zero;
            if (next > duration) return duration;
            return next;
        }
    }
}
