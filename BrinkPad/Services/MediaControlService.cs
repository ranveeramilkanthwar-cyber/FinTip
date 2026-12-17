using System;
using System.Threading;
using BrinkPad.Input;
using BrinkPad.Models;
using Windows.Foundation;
using Windows.Media.Control;

namespace BrinkPad.Services
{
    public sealed class MediaSeekStatus
    {
        public bool HasSession { get; set; }
        public bool SeekSupported { get; set; }
        public string Title { get; set; }
        public string ActionHint { get; set; }
        public double ProgressNormalized { get; set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; }
    }

    /// <summary>
    /// Integrates with Windows 10/11 GlobalSystemMediaTransportControlsSessionManager (SMTC).
    /// - Slow slide along the bottom edge steps +/-10 seconds relative to the current
    ///   track's live playback timestamp (never resetting to 00:00).
    /// - Quick swipe skips Previous / Next track.
    /// </summary>
    public sealed class MediaControlService : IMediaControlService
    {
        private const double TenSecondStepTravel = 0.07;
        private const uint QuickSwipeDelayMs = 240;

        private readonly object _sync = new object();
        private GlobalSystemMediaTransportControlsSessionManager _sessionManager;
        private bool _smtcUnavailable;

        private GlobalSystemMediaTransportControlsSession _scrubSession;
        private bool _scrubHasSession;
        private bool _scrubCanSeek;
        private bool _scrubDirty;
        private string _scrubTitle = "Media";
        private TimeSpan _scrubStartTime = TimeSpan.Zero;
        private TimeSpan _scrubDuration = TimeSpan.Zero;
        private TimeSpan _scrubPosition = TimeSpan.Zero;
        private long _scrubStartTicks;
        private double _stepAccumulator;
        private double _fallbackVisualLevel = 0.5;
        private string _lastSeekActionHint = "10s Step Seek";

        // Recent seek memory so consecutive slow slides continue smoothly even before SMTC refreshes Position
        private string _lastCommittedTitle = string.Empty;
        private TimeSpan _lastCommittedDuration = TimeSpan.Zero;
        private TimeSpan _lastCommittedPosition = TimeSpan.Zero;
        private DateTimeOffset _lastCommittedUtc = DateTimeOffset.MinValue;
        private bool _lastCommittedWasPlaying;

        public void PlayPause()
        {
            var session = TryGetCurrentSession();
            if (session != null)
            {
                try
                {
                    WaitWinRtBool(session.TryTogglePlayPauseAsync());
                    return;
                }
                catch { }
            }
            SystemControlService.SendSingleKey(NativeMethods.VK_MEDIA_PLAY_PAUSE, true);
        }

        public void NextTrack()
        {
            _lastCommittedUtc = DateTimeOffset.MinValue;
            var session = TryGetCurrentSession();
            if (session != null)
            {
                try
                {
                    WaitWinRtBool(session.TrySkipNextAsync());
                    return;
                }
                catch { }
            }
            SystemControlService.SendSingleKey(NativeMethods.VK_MEDIA_NEXT_TRACK, true);
        }

        public void PreviousTrack()
        {
            _lastCommittedUtc = DateTimeOffset.MinValue;
            var session = TryGetCurrentSession();
            if (session != null)
            {
                try
                {
                    WaitWinRtBool(session.TrySkipPreviousAsync());
                    return;
                }
                catch { }
            }
            SystemControlService.SendSingleKey(NativeMethods.VK_MEDIA_PREV_TRACK, true);
        }

        public void HandleBottomSwipeTrackSkip(double netDisplacement, bool reverseDirection)
        {
            double dir = reverseDirection ? -netDisplacement : netDisplacement;
            if (dir >= 0.0) NextTrack();
            else PreviousTrack();
        }

        private void BeginScrubSession()
        {
            _scrubSession = TryGetCurrentSession();
            _scrubHasSession = false;
            _scrubCanSeek = false;
            _scrubDirty = false;
            _scrubTitle = "Media";
            _scrubStartTime = TimeSpan.Zero;
            _scrubDuration = TimeSpan.Zero;
            _scrubPosition = TimeSpan.Zero;
            _scrubStartTicks = Environment.TickCount;
            _stepAccumulator = 0.0;
            _fallbackVisualLevel = 0.5;
            _lastSeekActionHint = "Slide +/-10s from current";

            if (_scrubSession == null) return;

            try
            {
                var props = WaitWinRt(_scrubSession.TryGetMediaPropertiesAsync());
                if (props != null && !string.IsNullOrWhiteSpace(props.Title))
                {
                    _scrubTitle = props.Title;
                }

                var timeline = _scrubSession.GetTimelineProperties();
                var playback = _scrubSession.GetPlaybackInfo();
                bool isPlaying = playback != null && playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                bool canSeek = playback != null && playback.Controls != null && playback.Controls.IsPlaybackPositionEnabled;

                if (timeline != null && timeline.EndTime > timeline.StartTime)
                {
                    _scrubHasSession = true;
                    _scrubCanSeek = canSeek;
                    _scrubStartTime = timeline.StartTime;
                    _scrubDuration = timeline.EndTime - timeline.StartTime;

                    TimeSpan computed = MediaTimelineMath.ComputeCurrentTrackPosition(
                        timeline.StartTime,
                        timeline.EndTime,
                        timeline.Position,
                        timeline.LastUpdatedTime.ToUniversalTime(),
                        DateTimeOffset.UtcNow,
                        isPlaying);

                    // If SMTC hasn't propagated a seek we committed in the last 2s on the same track,
                    // preserve continuity from our last committed timestamp.
                    if (_lastCommittedUtc != DateTimeOffset.MinValue &&
                        (DateTimeOffset.UtcNow - _lastCommittedUtc).TotalSeconds < 2.0 &&
                        string.Equals(_lastCommittedTitle, _scrubTitle, StringComparison.Ordinal) &&
                        _lastCommittedDuration == _scrubDuration &&
                        timeline.LastUpdatedTime.ToUniversalTime() < _lastCommittedUtc)
                    {
                        TimeSpan extra = _lastCommittedWasPlaying ? (DateTimeOffset.UtcNow - _lastCommittedUtc) : TimeSpan.Zero;
                        TimeSpan predicted = _lastCommittedPosition + extra;
                        if (predicted < TimeSpan.Zero) predicted = TimeSpan.Zero;
                        if (predicted > _scrubDuration) predicted = _scrubDuration;
                        computed = predicted;
                    }

                    _scrubPosition = computed;
                }
            }
            catch { }
        }

        /// <summary>
        /// Steps media forward or backward in 10-second increments relative to the active
        /// track's current playback timestamp during a slow bottom-edge drag.
        /// </summary>
        public MediaSeekStatus ScrubByDelta(double deltaNormalized, bool reverseDirection, bool allowSeek, bool isInitialFrame)
        {
            if (isInitialFrame)
            {
                BeginScrubSession();
            }

            double effectiveDelta = reverseDirection ? -deltaNormalized : deltaNormalized;
            if (allowSeek)
            {
                _stepAccumulator += effectiveDelta;
                int pendingSteps = 0;
                while (_stepAccumulator >= TenSecondStepTravel)
                {
                    _stepAccumulator -= TenSecondStepTravel;
                    pendingSteps++;
                }
                while (_stepAccumulator <= -TenSecondStepTravel)
                {
                    _stepAccumulator += TenSecondStepTravel;
                    pendingSteps--;
                }

                if (pendingSteps != 0)
                {
                    for (int s = 0; s < Math.Abs(pendingSteps); s++)
                    {
                        int dir = pendingSteps > 0 ? 1 : -1;
                        if (_scrubHasSession && _scrubDuration > TimeSpan.Zero)
                        {
                            _scrubPosition = MediaTimelineMath.ApplyTenSecondStep(_scrubPosition, _scrubDuration, dir);
                            _scrubDirty = true;
                        }
                        _lastSeekActionHint = dir > 0 ? "+10s Forward" : "-10s Backward";
                    }

                    if (!_scrubHasSession || !_scrubCanSeek)
                    {
                        // Wait past quick-swipe threshold before sending fallback arrow keys
                        long elapsed = unchecked((uint)Environment.TickCount - (uint)_scrubStartTicks);
                        if (elapsed >= QuickSwipeDelayMs)
                        {
                            for (int s = 0; s < Math.Abs(pendingSteps); s++)
                            {
                                SystemControlService.SendSingleKey(pendingSteps > 0 ? NativeMethods.VK_RIGHT : NativeMethods.VK_LEFT, true);
                            }
                            _fallbackVisualLevel = SystemControlService.Clamp01(_fallbackVisualLevel + (pendingSteps * 0.08));
                        }
                    }
                }

                // Live SMTC commit once past the 240ms quick-swipe flick window
                if (_scrubHasSession && _scrubCanSeek && _scrubDirty)
                {
                    long elapsed = unchecked((uint)Environment.TickCount - (uint)_scrubStartTicks);
                    if (elapsed >= QuickSwipeDelayMs)
                    {
                        _scrubDirty = false;
                        CommitCurrentPosition();
                    }
                }
            }

            return new MediaSeekStatus
            {
                HasSession = _scrubHasSession,
                SeekSupported = _scrubCanSeek,
                Title = _scrubTitle,
                ActionHint = _lastSeekActionHint,
                Position = _scrubPosition,
                Duration = _scrubDuration,
                ProgressNormalized = _scrubHasSession && _scrubDuration.TotalSeconds > 0.001
                    ? SystemControlService.Clamp01(_scrubPosition.TotalSeconds / _scrubDuration.TotalSeconds)
                    : _fallbackVisualLevel
            };
        }

        public void CompleteBottomMediaGesture(bool wasQuickSwipe, double netDisplacement, bool reverseDirection, bool allowSeek)
        {
            if (wasQuickSwipe)
            {
                _scrubDirty = false;
                HandleBottomSwipeTrackSkip(netDisplacement, reverseDirection);
                return;
            }

            if (allowSeek && _scrubHasSession && _scrubCanSeek && _scrubDirty && _scrubSession != null)
            {
                _scrubDirty = false;
                CommitCurrentPosition();
            }
        }

        private void CommitCurrentPosition()
        {
            if (_scrubSession == null) return;
            try
            {
                var playback = _scrubSession.GetPlaybackInfo();
                _lastCommittedWasPlaying = playback != null &&
                                           playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                _lastCommittedTitle = _scrubTitle;
                _lastCommittedDuration = _scrubDuration;
                _lastCommittedPosition = _scrubPosition;
                _lastCommittedUtc = DateTimeOffset.UtcNow;

                var seekOp = _scrubSession.TryChangePlaybackPositionAsync((_scrubStartTime + _scrubPosition).Ticks);
                if (seekOp != null)
                {
                    seekOp.Completed = delegate { };
                }
            }
            catch { }
        }

        private GlobalSystemMediaTransportControlsSession TryGetCurrentSession()
        {
            if (_smtcUnavailable) return null;

            lock (_sync)
            {
                if (_sessionManager == null)
                {
                    try
                    {
                        _sessionManager = WaitWinRt(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                    }
                    catch
                    {
                        _smtcUnavailable = true;
                        return null;
                    }
                }
            }

            try
            {
                return _sessionManager != null ? _sessionManager.GetCurrentSession() : null;
            }
            catch
            {
                return null;
            }
        }

        private static T WaitWinRt<T>(IAsyncOperation<T> op)
        {
            if (op == null) return default(T);
            using (var ev = new ManualResetEventSlim(false))
            {
                op.Completed = delegate { ev.Set(); };
                if (op.Status == AsyncStatus.Started)
                {
                    ev.Wait(500);
                }
                return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
            }
        }

        private static bool WaitWinRtBool(IAsyncOperation<bool> op)
        {
            return WaitWinRt(op);
        }
    }
}
