using System;
using System.Collections.Generic;
using FinTip.Models;

namespace FinTip.Input
{
    /// <summary>
    /// Pure, deterministic Precision Touchpad gesture state machine:
    /// - Edge slides (Left, Right, Top, Bottom) with WholeEdge vs InsetZone active areas
    /// - Corner gestures (TopLeft, TopRight, BottomLeft, BottomRight): SingleTap, DoubleTap, LongPress
    /// - Dead zones, firmware Confidence + size palm rejection, multi-finger isolation
    /// - Snap-to-5% quantization accumulator & Precise sliding scaling
    /// </summary>
    public sealed class GestureEngine
    {
        private enum TrackingPhase
        {
            Idle = 0,
            PendingTouch = 1,
            ActiveEdgeSlide = 2,
            RejectedOrCompleted = 3
        }

        private readonly IModifierStateProvider _modifierProvider;

        private TrackingPhase _phase = TrackingPhase.Idle;
        private uint _trackedContactId;
        private long _touchDownMs;
        private double _startX;
        private double _startY;
        private double _lastX;
        private double _lastY;
        private double _lastEmitAlong;
        private double _snapAccumulator;
        private bool _isFirstDelta;

        private PadEdge _candidateEdge = PadEdge.None;
        private PadCorner _candidateCorner = PadCorner.None;
        private PadEdge _lockedEdge = PadEdge.None;
        private EdgeAction _lockedAction = EdgeAction.None;
        private bool _longPressFired;

        // Pending corner tap state for SingleTap vs DoubleTap disambiguation
        private PadCorner _pendingTapCorner = PadCorner.None;
        private long _pendingTapTimeMs;
        private bool _hasPendingSingleTap;
        private bool _hasPendingTapSequence;

        private AppProfile _activeProfile = AppProfile.CreateDefault();
        private DeadZoneSettings _deadZones = new DeadZoneSettings();
        private double _normalSensitivity = 1.30;
        private double _preciseSensitivity = 0.50;
        private bool _isPaused;
        private bool _isFullscreenSuppressed;
        private bool _pointerHeld;

        public event EventHandler<EdgeSlideDeltaEventArgs> EdgeSlideDelta;
        public event EventHandler<EdgeSlideEndedEventArgs> EdgeSlideEnded;
        public event EventHandler<CornerTriggeredEventArgs> CornerTriggered;
        public event EventHandler<bool> PointerHoldRequested;
        public event EventHandler<TouchStateSnapshot> StateChanged;

        public GestureEngine(IModifierStateProvider modifierProvider)
        {
            _modifierProvider = modifierProvider;
        }

        public bool IsPaused
        {
            get { return _isPaused; }
        }

        public bool IsSlideActive
        {
            get { return _phase == TrackingPhase.ActiveEdgeSlide; }
        }

        public bool IsPointerHeld
        {
            get { return _pointerHeld; }
        }

        public void Configure(
            AppProfile activeProfile,
            DeadZoneSettings deadZones,
            double normalSensitivity,
            double preciseSensitivity,
            bool isPaused,
            bool isFullscreenSuppressed)
        {
            _activeProfile = activeProfile ?? AppProfile.CreateDefault();
            _deadZones = deadZones ?? new DeadZoneSettings();
            _normalSensitivity = normalSensitivity > 0.05 ? normalSensitivity : 1.30;
            _preciseSensitivity = preciseSensitivity > 0.05 ? preciseSensitivity : 0.50;
            _isPaused = isPaused;
            _isFullscreenSuppressed = isFullscreenSuppressed;

            if (_isPaused || _isFullscreenSuppressed || _activeProfile.DisableAllGestures)
            {
                AbortActiveGesture("Gestures paused/disabled");
            }
        }

        public void ProcessFrame(TouchFrame frame)
        {
            if (frame == null) return;

            var activeContacts = new List<TouchContact>();
            if (frame.Contacts != null)
            {
                for (int i = 0; i < frame.Contacts.Count; i++)
                {
                    if (frame.Contacts[i].TipDown)
                    {
                        activeContacts.Add(frame.Contacts[i]);
                    }
                }
            }

            int effectiveCount = Math.Max(frame.ReportedContactCount, activeContacts.Count);

            if (activeContacts.Count == 0)
            {
                HandleAllContactsLifted(frame.TimestampMs);
                return;
            }

            if (_isPaused || _isFullscreenSuppressed || _activeProfile.DisableAllGestures)
            {
                var c0 = activeContacts[0];
                EmitState(true, effectiveCount, c0.X, c0.Y, c0.Confidence, PadEdge.None, PadCorner.None, "Paused/Disabled");
                return;
            }

            // Multi-finger guard: leave 2/3/4 finger Windows Precision Touchpad gestures untouched
            if (effectiveCount != 1 || activeContacts.Count != 1)
            {
                AbortActiveGesture("Multi-finger gesture");
                var c0 = activeContacts[0];
                EmitState(true, effectiveCount, c0.X, c0.Y, c0.Confidence, PadEdge.None, PadCorner.None, "Multi-finger ignored");
                return;
            }

            var contact = activeContacts[0];

            // Palm / thumb rejection via PTP Confidence flag & contact dimensions
            if (!contact.Confidence || IsPalmContact(contact))
            {
                AbortActiveGesture("Palm/low-confidence rejected");
                EmitState(true, 1, contact.X, contact.Y, contact.Confidence, PadEdge.None, PadCorner.None, "Palm rejected");
                return;
            }

            if (_phase == TrackingPhase.Idle)
            {
                BeginNewTouch(contact, frame.TimestampMs);
                return;
            }

            if (contact.ContactId != _trackedContactId)
            {
                // New primary contact replaced previous without an explicit 0-contact gap
                HandleAllContactsLifted(frame.TimestampMs);
                BeginNewTouch(contact, frame.TimestampMs);
                return;
            }

            ContinueTouch(contact, frame.TimestampMs);
        }

        /// <summary>
        /// Periodic timer tick (e.g. every 20-30ms) to flush SingleTap after DoubleTap window
        /// expires and trigger LongPress even if the touchpad stops sending stationary packets.
        /// </summary>
        public void Tick(long nowMs)
        {
            bool tappingSamePendingCorner = _phase == TrackingPhase.PendingTouch &&
                                            _candidateCorner != PadCorner.None &&
                                            _candidateCorner == _pendingTapCorner &&
                                            !_longPressFired;

            if (_hasPendingTapSequence && !tappingSamePendingCorner && (nowMs - _pendingTapTimeMs) >= _deadZones.DoubleTapWindowMs)
            {
                PadCorner corner = _pendingTapCorner;
                bool fireSingle = _hasPendingSingleTap;
                _hasPendingTapSequence = false;
                _hasPendingSingleTap = false;
                _pendingTapCorner = PadCorner.None;
                if (fireSingle)
                {
                    FireCornerGesture(corner, CornerGestureType.SingleTap);
                }
            }

            if (_phase == TrackingPhase.PendingTouch &&
                _candidateCorner != PadCorner.None &&
                !_longPressFired &&
                (nowMs - _touchDownMs) >= _deadZones.LongPressHoldMs)
            {
                double dx = _lastX - _startX;
                double dy = _lastY - _startY;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double cornerJitter = Math.Max(_deadZones.CornerMaxJitter, 0.055);
                if (dist <= cornerJitter && IsModifierOk())
                {
                    var map = _activeProfile.GetCornerMap(_candidateCorner);
                    if (map != null && map.LongPress != null && map.LongPress.ActionType != ShortcutActionType.None)
                    {
                        _longPressFired = true;
                        _phase = TrackingPhase.RejectedOrCompleted;
                        FireCornerGesture(_candidateCorner, CornerGestureType.LongPress);
                        EmitState(true, 1, _lastX, _lastY, true, PadEdge.None, _candidateCorner, "Corner Long Press");
                    }
                }
            }
        }

        private void BeginNewTouch(TouchContact contact, long timestampMs)
        {
            _trackedContactId = contact.ContactId;
            _touchDownMs = timestampMs;
            _startX = contact.X;
            _startY = contact.Y;
            _lastX = contact.X;
            _lastY = contact.Y;
            _longPressFired = false;
            _snapAccumulator = 0.0;
            _lockedEdge = PadEdge.None;
            _lockedAction = EdgeAction.None;

            if (!IsModifierOk())
            {
                _phase = TrackingPhase.RejectedOrCompleted;
                EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Waiting for modifier");
                return;
            }

            _candidateCorner = ClassifyCorner(contact.X, contact.Y);
            _candidateEdge = ClassifyStartingEdge(contact.X, contact.Y);

            if (_candidateCorner == PadCorner.None && _candidateEdge == PadEdge.None)
            {
                _phase = TrackingPhase.RejectedOrCompleted;
                EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Interior cursor area");
                return;
            }

            _phase = TrackingPhase.PendingTouch;
            EmitState(true, 1, contact.X, contact.Y, true, _candidateEdge, _candidateCorner, "Edge/Corner armed");
        }

        private void ContinueTouch(TouchContact contact, long timestampMs)
        {
            _lastX = contact.X;
            _lastY = contact.Y;

            if (_phase == TrackingPhase.RejectedOrCompleted)
            {
                EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Ignored");
                return;
            }

            if (!IsModifierOk())
            {
                AbortActiveGesture("Modifier released");
                EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Modifier released");
                return;
            }

            if (_phase == TrackingPhase.PendingTouch)
            {
                // Check Long Press if still within corner jitter threshold
                if (_candidateCorner != PadCorner.None && !_longPressFired && (timestampMs - _touchDownMs) >= _deadZones.LongPressHoldMs)
                {
                    double cDx = contact.X - _startX;
                    double cDy = contact.Y - _startY;
                    double cornerJitter = Math.Max(_deadZones.CornerMaxJitter, 0.055);
                    if (Math.Sqrt(cDx * cDx + cDy * cDy) <= cornerJitter)
                    {
                        var map = _activeProfile.GetCornerMap(_candidateCorner);
                        if (map != null && map.LongPress != null && map.LongPress.ActionType != ShortcutActionType.None)
                        {
                            _longPressFired = true;
                            _phase = TrackingPhase.RejectedOrCompleted;
                            FireCornerGesture(_candidateCorner, CornerGestureType.LongPress);
                            EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, _candidateCorner, "Corner Long Press");
                            return;
                        }
                    }
                }

                // Check Edge Slide commitment
                if (_candidateEdge != PadEdge.None)
                {
                    EdgeAction action = _activeProfile.GetEffectiveEdgeAction(_candidateEdge);
                    if (action != EdgeAction.None)
                    {
                        double alongTravel;
                        double perpTravel;
                        ComputeAxisTravel(_candidateEdge, _startX, _startY, contact.X, contact.Y, out alongTravel, out perpTravel);
                        double distFromEdge = GetDistanceFromEdge(_candidateEdge, contact.X, contact.Y);
                        double edgeW = GetEffectiveEdgeWidth(_candidateEdge);

                        // If finger leaves the outer edge rim toward the pad interior before locking,
                        // immediately release to normal cursor motion without interrupting the user.
                        if (distFromEdge > Math.Max(edgeW * 1.75, 0.085) ||
                            (perpTravel > Math.Max(edgeW * 1.25, 0.055) && alongTravel < perpTravel * 1.25))
                        {
                            _phase = TrackingPhase.RejectedOrCompleted;
                            EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Normal cursor (left edge)");
                            return;
                        }

                        long elapsed = timestampMs - _touchDownMs;
                        bool passedThreshold = alongTravel >= _deadZones.SlideActivationTravel &&
                                               alongTravel >= perpTravel * _deadZones.AxisLockRatio &&
                                               (elapsed >= _deadZones.DwellThresholdMs || alongTravel >= _deadZones.SlideActivationTravel * 1.6);

                        if (passedThreshold)
                        {
                            LockEdgeSlide(_candidateEdge, action, contact);
                            return;
                        }
                    }
                }

                EmitState(true, 1, contact.X, contact.Y, true, _candidateEdge, _candidateCorner, "Armed");
                return;
            }

            if (_phase == TrackingPhase.ActiveEdgeSlide)
            {
                // If user deliberately moves far inward toward center of pad, end slide & restore cursor
                double distFromEdge = GetDistanceFromEdge(_lockedEdge, contact.X, contact.Y);
                if (distFromEdge > Math.Max(0.14, _deadZones.EdgeWidthRatio * 2.6))
                {
                    HandleAllContactsLifted(timestampMs);
                    _phase = TrackingPhase.RejectedOrCompleted;
                    EmitState(true, 1, contact.X, contact.Y, true, PadEdge.None, PadCorner.None, "Returned to cursor");
                    return;
                }

                if (_pointerHeld)
                {
                    // Refresh pointer-hold heartbeat on every active slide packet
                    var holdHandler = PointerHoldRequested;
                    if (holdHandler != null) holdHandler(this, true);
                }

                double along = GetNormalizedEdgePosition(_lockedEdge, contact.X, contact.Y);
                double rawDelta = along - _lastEmitAlong;
                _lastEmitAlong = along;

                double sensitivity = _activeProfile.PreciseSliding ? _preciseSensitivity : _normalSensitivity;
                double scaledDelta = rawDelta * sensitivity;

                if (Math.Abs(scaledDelta) > 0.0001)
                {
                    if (_activeProfile.SnapToFivePercent && _lockedAction != EdgeAction.MediaStrip && _lockedAction != EdgeAction.ScrollVertical)
                    {
                        _snapAccumulator += scaledDelta;
                        double emittedSnap = 0.0;
                        while (_snapAccumulator >= 0.05)
                        {
                            emittedSnap += 0.05;
                            _snapAccumulator -= 0.05;
                        }
                        while (_snapAccumulator <= -0.05)
                        {
                            emittedSnap -= 0.05;
                            _snapAccumulator += 0.05;
                        }

                        if (Math.Abs(emittedSnap) >= 0.049)
                        {
                            EmitEdgeDelta(along, emittedSnap);
                        }
                    }
                    else
                    {
                        EmitEdgeDelta(along, scaledDelta);
                    }
                }

                EmitState(true, 1, contact.X, contact.Y, true, _lockedEdge, PadCorner.None, "Sliding " + _lockedEdge);
            }
        }

        private void LockEdgeSlide(PadEdge edge, EdgeAction action, TouchContact contact)
        {
            _phase = TrackingPhase.ActiveEdgeSlide;
            _lockedEdge = edge;
            _lockedAction = action;
            _isFirstDelta = true;
            _snapAccumulator = 0.0;

            double startAlong = GetNormalizedEdgePosition(edge, _startX, _startY);
            double curAlong = GetNormalizedEdgePosition(edge, contact.X, contact.Y);
            _lastEmitAlong = curAlong;

            if (_activeProfile.HoldPointerWhileSliding && !_pointerHeld)
            {
                _pointerHeld = true;
                var holdHandler = PointerHoldRequested;
                if (holdHandler != null) holdHandler(this, true);
            }

            double sensitivity = _activeProfile.PreciseSliding ? _preciseSensitivity : _normalSensitivity;
            double initialDelta = (curAlong - startAlong) * sensitivity;
            if (_activeProfile.SnapToFivePercent && action != EdgeAction.MediaStrip && action != EdgeAction.ScrollVertical)
            {
                _snapAccumulator += initialDelta;
                double snappedInit = 0.0;
                while (_snapAccumulator >= 0.05)
                {
                    snappedInit += 0.05;
                    _snapAccumulator -= 0.05;
                }
                while (_snapAccumulator <= -0.05)
                {
                    snappedInit -= 0.05;
                    _snapAccumulator += 0.05;
                }
                EmitEdgeDelta(curAlong, Math.Abs(snappedInit) >= 0.049 ? snappedInit : 0.0);
            }
            else
            {
                EmitEdgeDelta(curAlong, initialDelta);
            }

            EmitState(true, 1, contact.X, contact.Y, true, _lockedEdge, PadCorner.None, "Sliding " + _lockedEdge);
        }

        private void EmitEdgeDelta(double normalizedPos, double delta)
        {
            var handler = EdgeSlideDelta;
            if (handler != null)
            {
                handler(this, new EdgeSlideDeltaEventArgs
                {
                    Edge = _lockedEdge,
                    Action = _lockedAction,
                    NormalizedEdgePosition = normalizedPos,
                    DeltaNormalized = delta,
                    SnapToFivePercent = _activeProfile.SnapToFivePercent,
                    ReverseMediaDirection = _activeProfile.BottomEdgeReverseDirection,
                    IsInitialFrame = _isFirstDelta
                });
            }
            _isFirstDelta = false;
        }

        private void HandleAllContactsLifted(long timestampMs)
        {
            if (_phase == TrackingPhase.ActiveEdgeSlide)
            {
                double startAlong = GetNormalizedEdgePosition(_lockedEdge, _startX, _startY);
                double endAlong = GetNormalizedEdgePosition(_lockedEdge, _lastX, _lastY);
                double net = endAlong - startAlong;
                long duration = timestampMs - _touchDownMs;
                bool quickSwipe = _lockedAction == EdgeAction.MediaStrip &&
                                  Math.Abs(net) >= 0.08 &&
                                  (duration <= 230 || !_activeProfile.BottomEdgeSlideToSeek);

                var endHandler = EdgeSlideEnded;
                if (endHandler != null)
                {
                    endHandler(this, new EdgeSlideEndedEventArgs
                    {
                        Edge = _lockedEdge,
                        Action = _lockedAction,
                        NetDisplacement = net,
                        DurationMs = duration,
                        WasQuickSwipe = quickSwipe,
                        ReverseMediaDirection = _activeProfile.BottomEdgeReverseDirection
                    });
                }
            }
            else if (_phase == TrackingPhase.PendingTouch && _candidateCorner != PadCorner.None && !_longPressFired)
            {
                double dx = _lastX - _startX;
                double dy = _lastY - _startY;
                double cornerJitter = Math.Max(_deadZones.CornerMaxJitter, 0.055);
                var map = _activeProfile.GetCornerMap(_candidateCorner);
                bool hasLongPress = map != null && map.LongPress != null && map.LongPress.ActionType != ShortcutActionType.None;
                long maxTapDuration = hasLongPress ? _deadZones.LongPressHoldMs : Math.Max(_deadZones.LongPressHoldMs + 180, 650);
                if (Math.Sqrt(dx * dx + dy * dy) <= cornerJitter && (timestampMs - _touchDownMs) < maxTapDuration)
                {
                    HandleCornerTap(_candidateCorner, timestampMs);
                }
            }

            ReleasePointerHoldIfNeeded();
            _phase = TrackingPhase.Idle;
            _candidateEdge = PadEdge.None;
            _candidateCorner = PadCorner.None;
            _lockedEdge = PadEdge.None;
            _lockedAction = EdgeAction.None;
            EmitState(false, 0, _lastX, _lastY, true, PadEdge.None, PadCorner.None, "Idle");
        }

        private void HandleCornerTap(PadCorner corner, long timestampMs)
        {
            var map = _activeProfile.GetCornerMap(corner);
            if (map == null) return;

            bool hasSingle = map.SingleTap != null && map.SingleTap.ActionType != ShortcutActionType.None;
            bool hasDouble = map.DoubleTap != null && map.DoubleTap.ActionType != ShortcutActionType.None;

            if (!hasSingle && !hasDouble) return;

            if (_hasPendingTapSequence && _pendingTapCorner == corner && (_touchDownMs - _pendingTapTimeMs) <= _deadZones.DoubleTapWindowMs)
            {
                _hasPendingTapSequence = false;
                _hasPendingSingleTap = false;
                _pendingTapCorner = PadCorner.None;
                if (hasDouble)
                {
                    FireCornerGesture(corner, CornerGestureType.DoubleTap);
                }
                return;
            }

            if (hasSingle && !hasDouble)
            {
                // Zero-latency single tap when no double-tap is mapped to this corner
                _hasPendingTapSequence = false;
                _hasPendingSingleTap = false;
                _pendingTapCorner = PadCorner.None;
                FireCornerGesture(corner, CornerGestureType.SingleTap);
                return;
            }

            // Wait for DoubleTapWindowMs (either DoubleTap completes or Tick fires SingleTap if bound)
            _pendingTapCorner = corner;
            _pendingTapTimeMs = timestampMs;
            _hasPendingTapSequence = true;
            _hasPendingSingleTap = hasSingle;
        }

        private void FireCornerGesture(PadCorner corner, CornerGestureType gestureType)
        {
            var map = _activeProfile.GetCornerMap(corner);
            if (map == null) return;
            var binding = map.GetBinding(gestureType);
            if (binding == null || binding.ActionType == ShortcutActionType.None) return;

            var handler = CornerTriggered;
            if (handler != null)
            {
                handler(this, new CornerTriggeredEventArgs
                {
                    Corner = corner,
                    GestureType = gestureType,
                    Binding = binding.Clone()
                });
            }
        }

        private void AbortActiveGesture(string reason)
        {
            ReleasePointerHoldIfNeeded();
            if (_phase != TrackingPhase.Idle)
            {
                _phase = TrackingPhase.RejectedOrCompleted;
                _lockedEdge = PadEdge.None;
                _lockedAction = EdgeAction.None;
            }
        }

        private void ReleasePointerHoldIfNeeded()
        {
            if (_pointerHeld)
            {
                _pointerHeld = false;
                var handler = PointerHoldRequested;
                if (handler != null) handler(this, false);
            }
        }

        private bool IsModifierOk()
        {
            if (_modifierProvider == null) return _activeProfile.RequiredModifier == RequiredModifierMode.None;
            return _modifierProvider.IsModifierSatisfied(_activeProfile.RequiredModifier);
        }

        private bool IsPalmContact(TouchContact c)
        {
            if (_deadZones.MaxPalmContactSize <= 0) return false;
            return (c.Width > _deadZones.MaxPalmContactSize) || (c.Height > _deadZones.MaxPalmContactSize);
        }

        public PadCorner ClassifyCorner(double x, double y)
        {
            double c = _deadZones.CornerZoneRatio;
            if (x <= c && y <= c) return PadCorner.TopLeft;
            if (x >= 1.0 - c && y <= c) return PadCorner.TopRight;
            if (x <= c && y >= 1.0 - c) return PadCorner.BottomLeft;
            if (x >= 1.0 - c && y >= 1.0 - c) return PadCorner.BottomRight;
            return PadCorner.None;
        }

        public double GetEffectiveEdgeWidth(PadEdge edge)
        {
            double e = _deadZones.EdgeWidthRatio;
            if (edge == PadEdge.Top || edge == PadEdge.Bottom)
            {
                // Touchpads are typically ~1.5-1.7x wider than tall, so scale vertical rim slightly
                // to keep top/bottom physical landing width comfortable (~4mm) while preserving >90% center.
                return Math.Max(e, Math.Min(0.068, e * 1.45));
            }
            return e;
        }

        public PadEdge ClassifyStartingEdge(double x, double y)
        {
            double eX = GetEffectiveEdgeWidth(PadEdge.Left);
            double eY = GetEffectiveEdgeWidth(PadEdge.Top);
            double inset = _activeProfile.ActiveArea == ActiveAreaMode.InsetZone ? _deadZones.InsetMarginRatio : 0.0;

            bool nearLeft = x <= eX;
            bool nearRight = x >= 1.0 - eX;
            bool nearTop = y <= eY;
            bool nearBottom = y >= 1.0 - eY;

            if (!nearLeft && !nearRight && !nearTop && !nearBottom) return PadEdge.None;

            // Pick closest edge proportionally if inside corner overlap
            double distLeft = nearLeft ? (x / Math.Max(0.001, eX)) : 2.0;
            double distRight = nearRight ? ((1.0 - x) / Math.Max(0.001, eX)) : 2.0;
            double distTop = nearTop ? (y / Math.Max(0.001, eY)) : 2.0;
            double distBottom = nearBottom ? ((1.0 - y) / Math.Max(0.001, eY)) : 2.0;

            double min = Math.Min(Math.Min(distLeft, distRight), Math.Min(distTop, distBottom));
            PadEdge edge = PadEdge.None;
            if (min == distLeft) edge = PadEdge.Left;
            else if (min == distRight) edge = PadEdge.Right;
            else if (min == distTop) edge = PadEdge.Top;
            else if (min == distBottom) edge = PadEdge.Bottom;

            if (inset > 0.0)
            {
                if (edge == PadEdge.Left || edge == PadEdge.Right)
                {
                    if (y < inset || y > 1.0 - inset) return PadEdge.None;
                }
                else if (edge == PadEdge.Top || edge == PadEdge.Bottom)
                {
                    if (x < inset || x > 1.0 - inset) return PadEdge.None;
                }
            }

            return edge;
        }

        public static double GetNormalizedEdgePosition(PadEdge edge, double x, double y)
        {
            switch (edge)
            {
                // Upward slide increases value (Y goes 1 -> 0, so normalized position is 1 - Y)
                case PadEdge.Left:
                case PadEdge.Right:
                    return Clamp01(1.0 - y);
                // Left-to-right slide increases value (X goes 0 -> 1)
                case PadEdge.Top:
                case PadEdge.Bottom:
                    return Clamp01(x);
                default:
                    return 0.0;
            }
        }

        private static double GetDistanceFromEdge(PadEdge edge, double x, double y)
        {
            switch (edge)
            {
                case PadEdge.Left: return x;
                case PadEdge.Right: return 1.0 - x;
                case PadEdge.Top: return y;
                case PadEdge.Bottom: return 1.0 - y;
                default: return 1.0;
            }
        }

        private static void ComputeAxisTravel(PadEdge edge, double sx, double sy, double cx, double cy, out double along, out double perp)
        {
            double dx = Math.Abs(cx - sx);
            double dy = Math.Abs(cy - sy);
            if (edge == PadEdge.Left || edge == PadEdge.Right)
            {
                along = dy;
                perp = dx;
            }
            else
            {
                along = dx;
                perp = dy;
            }
        }

        private static double Clamp01(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private void EmitState(bool active, int count, double x, double y, bool confidence, PadEdge edge, PadCorner corner, string text)
        {
            var handler = StateChanged;
            if (handler != null)
            {
                handler(this, new TouchStateSnapshot
                {
                    HasActiveTouch = active,
                    ContactCount = count,
                    X = x,
                    Y = y,
                    Confidence = confidence,
                    ActiveEdge = edge,
                    CandidateCorner = corner,
                    StatusText = text,
                    PointerHeld = _pointerHeld
                });
            }
        }
    }
}
