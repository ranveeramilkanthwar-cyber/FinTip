using System;
using System.Collections.Generic;
using System.IO;
using FinTip.Input;
using FinTip.Models;
using FinTip.Services;

namespace FinTip.Tests
{
    public sealed class MockModifierProvider : IModifierStateProvider
    {
        public bool Allow { get; set; }

        public bool IsModifierSatisfied(RequiredModifierMode mode)
        {
            if (mode == RequiredModifierMode.None) return true;
            return Allow;
        }
    }

    public static class TestRunner
    {
        private static int _passed;
        private static int _failed;

        public static int RunAll()
        {
            _passed = 0;
            _failed = 0;

            Run("RightEdgeVerticalSlideVolume", TestRightEdgeVolumeSlide);
            Run("LeftEdgeVerticalSlideBrightness", TestLeftEdgeBrightnessSlide);
            Run("TopEdgeHorizontalSlideBacklight", TestTopEdgeBacklightSlide);
            Run("BottomEdgeMediaSeekAndQuickSwipeReverse", TestBottomEdgeMediaStrip);
            Run("BottomEdgeRelativeTimelineScrubFromCurrentPosition", TestMediaTimelineFromCurrentPosition);
            Run("SwapLeftAndRightSides", TestSwapSides);
            Run("ActiveAreaWholeEdgeVsInsetZone", TestActiveAreaInsetZone);
            Run("RequiredModifierGuard", TestRequiredModifierGuard);
            Run("PointerHoldLifecycleAndMultiFingerAbort", TestPointerHoldAndMultiFingerAbort);
            Run("SnapToFivePercentAndPreciseMode", TestSnapAndPreciseMode);
            Run("CornerSingleDoubleAndLongPress", TestCornerGestures);
            Run("PalmRejectionAndInteriorDrift", TestPalmAndInteriorDrift);
            Run("EdgeInwardEscapeNeverInterruptsCursor", TestEdgeInwardEscape);
            Run("PerAppProfileResolutionAndJsonRoundTrip", TestProfileMatchingAndJsonRoundTrip);
            Run("LegacyConfigV1MigrationToPortableV2", TestLegacyMigration);
            Run("ConfigEncryptionAes256HmacAndSha256Integrity", TestConfigEncryptionAndHashing);
            Run("SystemVolumeSubPercentAndCommandParsing", TestSystemControlHelpers);
            Run("HapticDetentBuckets", TestHapticDetentBuckets);
            Run("AllFourCornersDoubleTapAcrossHoldSpan", TestAllFourCornersDoubleTapWithHoldSpan);
            Run("TopAndBottomAspectRimWithWobble", TestTopAndBottomAspectRimAndWobble);
            Run("StationaryLongPressAndScrollVertical", TestStationaryLongPressAndScrollVertical);
            Run("SnapInitialFlushAndMonotonicClock", TestSnapInitialFlushAndMonotonicClock);

            Console.WriteLine("==========================================");
            Console.WriteLine(string.Format("FinTip Tests: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond) throw new Exception(message);
        }

        private static void AssertNear(double actual, double expected, double tol, string message)
        {
            if (Math.Abs(actual - expected) > tol)
            {
                throw new Exception(string.Format("{0} (expected {1:F4}, got {2:F4})", message, expected, actual));
            }
        }

        private static TouchFrame Frame1(long t, double x, double y, bool tip = true, bool conf = true, double w = 0.02, double h = 0.02)
        {
            var f = new TouchFrame { TimestampMs = t, ReportedContactCount = tip ? 1 : 0 };
            if (tip)
            {
                f.Contacts.Add(new TouchContact
                {
                    ContactId = 1,
                    TipDown = true,
                    Confidence = conf,
                    X = x,
                    Y = y,
                    Width = w,
                    Height = h
                });
            }
            return f;
        }

        private static void TestRightEdgeVolumeSlide()
        {
            var mod = new MockModifierProvider();
            var engine = new GestureEngine(mod);
            var profile = AppProfile.CreateDefault();
            engine.Configure(profile, new DeadZoneSettings(), 1.0, 0.35, false, false);

            var deltas = new List<EdgeSlideDeltaEventArgs>();
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e) { deltas.Add(e); };

            engine.ProcessFrame(Frame1(0, 0.96, 0.80));
            engine.ProcessFrame(Frame1(50, 0.96, 0.70)); // +0.10 upward -> locks right edge
            engine.ProcessFrame(Frame1(90, 0.96, 0.50)); // +0.20 upward
            engine.ProcessFrame(Frame1(130, 0.96, 0.65)); // -0.15 downward
            engine.ProcessFrame(Frame1(160, 0.96, 0.65, false));

            Assert(deltas.Count == 3, "Expected 3 edge delta events");
            Assert(deltas[0].Edge == PadEdge.Right && deltas[0].Action == EdgeAction.Volume, "Expected Right=Volume");
            AssertNear(deltas[0].DeltaNormalized + deltas[1].DeltaNormalized + deltas[2].DeltaNormalized, 0.15, 0.001, "Net upward volume delta");
        }

        private static void TestLeftEdgeBrightnessSlide()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            engine.Configure(AppProfile.CreateDefault(), new DeadZoneSettings(), 1.0, 0.35, false, false);

            double total = 0;
            EdgeAction seen = EdgeAction.None;
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e)
            {
                seen = e.Action;
                total += e.DeltaNormalized;
            };

            engine.ProcessFrame(Frame1(0, 0.03, 0.75));
            engine.ProcessFrame(Frame1(45, 0.03, 0.45));
            engine.ProcessFrame(Frame1(80, 0.03, 0.45, false));

            Assert(seen == EdgeAction.Brightness, "Expected Left=Brightness");
            AssertNear(total, 0.30, 0.001, "Expected +0.30 brightness delta");
        }

        private static void TestTopEdgeBacklightSlide()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            engine.Configure(AppProfile.CreateDefault(), new DeadZoneSettings(), 1.0, 0.35, false, false);

            double total = 0;
            EdgeAction seen = EdgeAction.None;
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e)
            {
                seen = e.Action;
                total += e.DeltaNormalized;
            };

            engine.ProcessFrame(Frame1(0, 0.25, 0.03));
            engine.ProcessFrame(Frame1(45, 0.65, 0.03));
            engine.ProcessFrame(Frame1(80, 0.65, 0.03, false));

            Assert(seen == EdgeAction.KeyboardBacklight, "Expected Top=KeyboardBacklight");
            AssertNear(total, 0.40, 0.001, "Expected +0.40 keyboard backlight delta");
        }

        private static void TestBottomEdgeMediaStrip()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.BottomEdgeReverseDirection = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            EdgeSlideEndedEventArgs ended = null;
            bool reverseFlagSeen = false;
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e) { reverseFlagSeen = e.ReverseMediaDirection; };
            engine.EdgeSlideEnded += delegate(object s, EdgeSlideEndedEventArgs e) { ended = e; };

            engine.ProcessFrame(Frame1(0, 0.30, 0.96));
            engine.ProcessFrame(Frame1(50, 0.55, 0.96));
            engine.ProcessFrame(Frame1(110, 0.55, 0.96, false));

            Assert(reverseFlagSeen, "Expected ReverseMediaDirection propagated");
            Assert(ended != null && ended.WasQuickSwipe, "Expected quick swipe flag on fast bottom edge swipe");
            AssertNear(ended.NetDisplacement, 0.25, 0.001, "Net horizontal displacement");

            // Slow deliberate scrub (>= 240ms) stays on current track (WasQuickSwipe == false)
            ended = null;
            engine.ProcessFrame(Frame1(500, 0.30, 0.96));
            engine.ProcessFrame(Frame1(620, 0.40, 0.96));
            engine.ProcessFrame(Frame1(820, 0.55, 0.96));
            engine.ProcessFrame(Frame1(860, 0.55, 0.96, false));
            Assert(ended != null && !ended.WasQuickSwipe, "Slow scrub must NOT trigger quick-swipe track skip");
        }

        private static void TestMediaTimelineFromCurrentPosition()
        {
            // Suppose track is 4:00 (240s), SMTC Position was 0:00 at LastUpdatedUtc = 75s ago while playing.
            // True current position MUST be 1:15 (75s), NOT 0:00 (starting) and NOT 4:00 (ending)!
            var start = TimeSpan.Zero;
            var end = TimeSpan.FromMinutes(4);
            var now = DateTimeOffset.UtcNow;
            var lastUpdated = now.AddSeconds(-75);

            var livePlaying = MediaTimelineMath.ComputeCurrentTrackPosition(start, end, TimeSpan.Zero, lastUpdated, now, true);
            AssertNear(livePlaying.TotalSeconds, 75.0, 0.01, "Live playing position must include elapsed time since LastUpdatedTime");

            // If paused at 2:15 (135s) 75s ago, position must stay at 135s
            var paused = MediaTimelineMath.ComputeCurrentTrackPosition(start, end, TimeSpan.FromSeconds(135), lastUpdated, now, false);
            AssertNear(paused.TotalSeconds, 135.0, 0.01, "Paused position must stay at reported paused timestamp");

            // Step +10s forward and -10s backward from that exact 75s point (never from 0:00)
            var stepForward = MediaTimelineMath.ApplyTenSecondStep(livePlaying, end, 1);
            AssertNear(stepForward.TotalSeconds, 85.0, 0.01, "Slow forward must add +10s from 75s -> 85s");
            var stepForward2 = MediaTimelineMath.ApplyTenSecondStep(stepForward, end, 1);
            AssertNear(stepForward2.TotalSeconds, 95.0, 0.01, "Second slow step must add +10s -> 95s");
            var stepBack = MediaTimelineMath.ApplyTenSecondStep(stepForward2, end, -1);
            AssertNear(stepBack.TotalSeconds, 85.0, 0.01, "Slow backward must subtract -10s -> 85s");

            // Clamping bounds: cannot go below 0s or past track duration
            AssertNear(MediaTimelineMath.ApplyTenSecondStep(TimeSpan.FromSeconds(4), end, -1).TotalSeconds, 0.0, 0.01, "Clamp backward to 0s");
            AssertNear(MediaTimelineMath.ApplyTenSecondStep(TimeSpan.FromSeconds(235), end, 1).TotalSeconds, 240.0, 0.01, "Clamp forward to track end");
        }

        private static void TestSwapSides()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.SwapLeftRightSides = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            EdgeAction rightAction = EdgeAction.None;
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e) { rightAction = e.Action; };

            engine.ProcessFrame(Frame1(0, 0.97, 0.70));
            engine.ProcessFrame(Frame1(50, 0.97, 0.50));
            engine.ProcessFrame(Frame1(70, 0.97, 0.50, false));

            Assert(rightAction == EdgeAction.Brightness, "Swapped Right edge should control Brightness");
        }

        private static void TestActiveAreaInsetZone()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.ActiveArea = ActiveAreaMode.InsetZone;
            var dz = new DeadZoneSettings { InsetMarginRatio = 0.18 };
            engine.Configure(p, dz, 1.0, 0.35, false, false);

            int count = 0;
            engine.EdgeSlideDelta += delegate { count++; };

            // Starting near top of right edge (Y=0.10 < 0.18) should be rejected in InsetZone
            engine.ProcessFrame(Frame1(0, 0.97, 0.10));
            engine.ProcessFrame(Frame1(50, 0.97, 0.35));
            engine.ProcessFrame(Frame1(80, 0.97, 0.35, false));
            Assert(count == 0, "InsetZone must ignore edge start outside middle zone");

            // Starting in middle (Y=0.50) must work
            engine.ProcessFrame(Frame1(200, 0.97, 0.50));
            engine.ProcessFrame(Frame1(250, 0.97, 0.35));
            engine.ProcessFrame(Frame1(280, 0.97, 0.35, false));
            Assert(count > 0, "InsetZone must allow edge start inside middle zone");
        }

        private static void TestRequiredModifierGuard()
        {
            var mod = new MockModifierProvider { Allow = false };
            var engine = new GestureEngine(mod);
            var p = AppProfile.CreateDefault();
            p.RequiredModifier = RequiredModifierMode.CtrlOrAlt;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            int count = 0;
            bool heldEver = false;
            engine.EdgeSlideDelta += delegate { count++; };
            engine.PointerHoldRequested += delegate(object s, bool h) { if (h) heldEver = true; };

            engine.ProcessFrame(Frame1(0, 0.97, 0.70));
            engine.ProcessFrame(Frame1(50, 0.97, 0.40));
            engine.ProcessFrame(Frame1(80, 0.97, 0.40, false));
            Assert(count == 0 && !heldEver, "Must not trigger without required modifier");

            mod.Allow = true;
            engine.ProcessFrame(Frame1(200, 0.97, 0.70));
            engine.ProcessFrame(Frame1(250, 0.97, 0.40));
            engine.ProcessFrame(Frame1(280, 0.97, 0.40, false));
            Assert(count > 0 && heldEver, "Must trigger when modifier is held");
        }

        private static void TestPointerHoldAndMultiFingerAbort()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.HoldPointerWhileSliding = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            bool currentlyHeld = false;
            engine.PointerHoldRequested += delegate(object s, bool h) { currentlyHeld = h; };

            engine.ProcessFrame(Frame1(0, 0.97, 0.70));
            engine.ProcessFrame(Frame1(45, 0.97, 0.50));
            Assert(currentlyHeld, "Pointer must be held once edge slide locks");

            // Second finger touches down -> must immediately release pointer hold!
            var twoFinger = new TouchFrame { TimestampMs = 70, ReportedContactCount = 2 };
            twoFinger.Contacts.Add(new TouchContact { ContactId = 1, TipDown = true, Confidence = true, X = 0.97, Y = 0.50 });
            twoFinger.Contacts.Add(new TouchContact { ContactId = 2, TipDown = true, Confidence = true, X = 0.50, Y = 0.50 });
            engine.ProcessFrame(twoFinger);
            Assert(!currentlyHeld, "Pointer hold must release immediately on 2-finger gesture");
        }

        private static void TestSnapAndPreciseMode()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.SnapToFivePercent = true;
            p.PreciseSliding = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.50, false, false);

            var deltas = new List<double>();
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e)
            {
                if (Math.Abs(e.DeltaNormalized) > 0.0001) deltas.Add(e.DeltaNormalized);
            };

            engine.ProcessFrame(Frame1(0, 0.96, 0.80));
            engine.ProcessFrame(Frame1(45, 0.96, 0.72)); // raw +0.08 * 0.50 = +0.04 (< 0.05) -> buffered
            Assert(deltas.Count == 0, "Should buffer sub-5% movement when SnapToFivePercent is enabled");
            engine.ProcessFrame(Frame1(90, 0.96, 0.68)); // +0.04 * 0.50 = +0.02 -> total +0.06 -> emits 0.05!
            Assert(deltas.Count == 1, "Should emit exact 5% step once accumulator crosses 0.05");
            AssertNear(deltas[0], 0.05, 0.0001, "Quantized step size");

            AssertNear(SystemControlService.QuantizeFivePercent(0.624), 0.60, 0.0001, "Quantize 62.4% -> 60%");
            AssertNear(SystemControlService.QuantizeFivePercent(0.626), 0.65, 0.0001, "Quantize 62.6% -> 65%");
        }

        private static void TestCornerGestures()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.TopRightCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.MuteToggle, "", "Mute");
            p.BottomLeftCorner.SingleTap = new CornerActionBinding(ShortcutActionType.MediaPlayPause, "", "Play");
            p.BottomLeftCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.MediaNextTrack, "", "Next");
            p.TopLeftCorner.LongPress = new CornerActionBinding(ShortcutActionType.LockScreen, "", "Lock");
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            var events = new List<CornerTriggeredEventArgs>();
            engine.CornerTriggered += delegate(object s, CornerTriggeredEventArgs e) { events.Add(e); };

            // 1. Double-tap TopRight (SingleTap is None) inside 10% corner
            engine.ProcessFrame(Frame1(0, 0.96, 0.04));
            engine.ProcessFrame(Frame1(50, 0.96, 0.04, false));
            engine.ProcessFrame(Frame1(140, 0.96, 0.04));
            engine.ProcessFrame(Frame1(190, 0.96, 0.04, false));
            Assert(events.Count == 1 && events[0].Corner == PadCorner.TopRight && events[0].GestureType == CornerGestureType.DoubleTap, "TopRight double tap failed");

            // 2. Stale tap after DoubleTapWindowMs must NOT trigger DoubleTap
            engine.Tick(600);
            engine.ProcessFrame(Frame1(610, 0.96, 0.04));
            engine.ProcessFrame(Frame1(650, 0.96, 0.04, false));
            engine.Tick(1100);
            Assert(events.Count == 1, "Single tap on corner with no SingleTap binding must not fire");

            // 3. Single tap on BottomLeft (which has both SingleTap and DoubleTap) fires after window
            engine.ProcessFrame(Frame1(1200, 0.04, 0.96));
            engine.ProcessFrame(Frame1(1240, 0.04, 0.96, false));
            Assert(events.Count == 1, "SingleTap must wait DoubleTapWindowMs when DoubleTap is also bound");
            engine.Tick(1600);
            Assert(events.Count == 2 && events[1].GestureType == CornerGestureType.SingleTap && events[1].Corner == PadCorner.BottomLeft, "BottomLeft SingleTap failed");

            // 4. Long press on TopLeft
            engine.ProcessFrame(Frame1(2000, 0.04, 0.04));
            engine.Tick(2500);
            engine.ProcessFrame(Frame1(2520, 0.04, 0.04, false));
            Assert(events.Count == 3 && events[2].GestureType == CornerGestureType.LongPress && events[2].Corner == PadCorner.TopLeft, "TopLeft LongPress failed");
        }

        private static void TestPalmAndInteriorDrift()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            engine.Configure(AppProfile.CreateDefault(), new DeadZoneSettings(), 1.0, 0.35, false, false);

            int deltas = 0;
            engine.EdgeSlideDelta += delegate { deltas++; };

            // Confidence == false rejected
            engine.ProcessFrame(Frame1(0, 0.97, 0.70, true, false));
            engine.ProcessFrame(Frame1(50, 0.97, 0.30, true, false));
            engine.ProcessFrame(Frame1(80, 0.97, 0.30, false, false));
            Assert(deltas == 0, "Low confidence palm contact must be rejected");

            // Contact width > MaxPalmContactSize rejected
            engine.ProcessFrame(Frame1(200, 0.97, 0.70, true, true, 0.45, 0.20));
            engine.ProcessFrame(Frame1(250, 0.97, 0.30, true, true, 0.45, 0.20));
            engine.ProcessFrame(Frame1(280, 0.97, 0.30, false, true));
            Assert(deltas == 0, "Oversized palm contact must be rejected");

            // Finger starts in interior and drifts onto right edge -> ignored!
            engine.ProcessFrame(Frame1(400, 0.50, 0.70));
            engine.ProcessFrame(Frame1(440, 0.97, 0.65));
            engine.ProcessFrame(Frame1(490, 0.97, 0.30));
            engine.ProcessFrame(Frame1(520, 0.97, 0.30, false));
            Assert(deltas == 0, "Touch starting in interior must never lock edge slide");
        }

        private static void TestEdgeInwardEscape()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.HoldPointerWhileSliding = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            int deltas = 0;
            bool held = false;
            engine.EdgeSlideDelta += delegate { deltas++; };
            engine.PointerHoldRequested += delegate(object s, bool h) { held = h; };

            // 1. Touch starts at 8% from right edge (inside normal cursor zone, outside 4.5% rim) -> never triggers
            engine.ProcessFrame(Frame1(0, 0.92, 0.70));
            engine.ProcessFrame(Frame1(60, 0.92, 0.40));
            engine.ProcessFrame(Frame1(90, 0.92, 0.40, false));
            Assert(deltas == 0 && !held, "8% from edge must stay pure normal cursor area");

            // 2. Touch starts inside 4.5% rim (X=0.97) then moves diagonally inward (X=0.89) -> releases to normal cursor
            engine.ProcessFrame(Frame1(200, 0.97, 0.70));
            engine.ProcessFrame(Frame1(240, 0.89, 0.68));
            engine.ProcessFrame(Frame1(290, 0.89, 0.40));
            engine.ProcessFrame(Frame1(320, 0.89, 0.40, false));
            Assert(deltas == 0 && !held, "Moving inward out of outer edge rim must not steal cursor");

            // 3. Valid outer-rim slide locks pointer, then sliding back into center (X=0.75) releases pointer hold
            engine.ProcessFrame(Frame1(500, 0.97, 0.75));
            engine.ProcessFrame(Frame1(560, 0.97, 0.60));
            Assert(deltas > 0 && held, "Expected valid outer-rim slide to engage");
            engine.ProcessFrame(Frame1(610, 0.75, 0.58));
            Assert(!held, "Moving far inward during slide must cleanly release pointer hold");
        }

        private static void TestProfileMatchingAndJsonRoundTrip()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "fintip_test_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new ProfileStore(tempFile);
                store.Config.Profiles[0].TopRightCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.SendKeyCombo, "Ctrl+Alt+Tab", "Switcher");
                store.ExportToFile(tempFile);

                var reloaded = new ProfileStore(tempFile);
                reloaded.ImportFromFile(tempFile);

                var figma = reloaded.ResolveEffectiveProfile("Figma");
                Assert(figma.DisableAllGestures, "Expected Figma profile to disable gestures");

                var unknown = reloaded.ResolveEffectiveProfile("explorer");
                Assert(unknown.Id == "default", "Expected fallback to default profile");
                Assert(unknown.TopRightCorner.DoubleTap.Argument == "Ctrl+Alt+Tab", "Expected JSON round-trip to preserve corner binding");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static void TestLegacyMigration()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "fintip_v1_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var v1 = FinTipConfig.CreateDefault();
                v1.ConfigVersion = 1;
                v1.NormalSensitivity = 1.0;
                v1.PreciseSensitivity = 0.35;
                v1.DeadZones.EdgeWidthRatio = 0.09;
                v1.DeadZones.CornerZoneRatio = 0.16;
                v1.DeadZones.SlideActivationTravel = 0.025;
                v1.DeadZones.AxisLockRatio = 1.6;
                v1.DeadZones.DwellThresholdMs = 35;
                v1.DeadZones.CornerMaxJitter = 0.06;
                File.WriteAllText(tempFile, ProfileStore.SerializeConfig(v1));

                var store = new ProfileStore(tempFile);
                store.Load();
                Assert(store.Config.ConfigVersion == 3, "Expected v1 config migrated to v3");
                AssertNear(store.Config.DeadZones.EdgeWidthRatio, 0.045, 0.0001, "Migrated EdgeWidthRatio");
                AssertNear(store.Config.DeadZones.CornerZoneRatio, 0.10, 0.0001, "Migrated CornerZoneRatio");
                AssertNear(store.Config.NormalSensitivity, 1.30, 0.0001, "Migrated NormalSensitivity");
                AssertNear(store.Config.PreciseSensitivity, 0.50, 0.0001, "Migrated PreciseSensitivity");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static void TestConfigEncryptionAndHashing()
        {
            string tempEnc = Path.Combine(Path.GetTempPath(), "fintip_enc_" + Guid.NewGuid().ToString("N") + ".fintipenc");
            try
            {
                var store = new ProfileStore(tempEnc + ".json");
                store.Config.Profiles[0].TopRightCorner.DoubleTap = new CornerActionBinding(ShortcutActionType.SendKeyCombo, "Win+D", "Desktop");
                string expectedHash = store.ComputeConfigSha256();
                Assert(expectedHash.Length == 64, "SHA-256 hex digest must be 64 characters");

                store.ExportEncryptedToFile(tempEnc, "StrongPassphrase!2026");
                string raw = File.ReadAllText(tempEnc);
                Assert(!raw.Contains("Win+D"), "Encrypted envelope must not leak plaintext bindings");

                var restored = new ProfileStore(tempEnc + ".restored.json");
                restored.ImportEncryptedFromFile(tempEnc, "StrongPassphrase!2026");
                Assert(restored.Config.Profiles[0].TopRightCorner.DoubleTap.Argument == "Win+D", "Decrypted config must restore corner binding");
                Assert(restored.ComputeConfigSha256() == expectedHash, "Decrypted config SHA-256 must match original");

                bool wrongPassRejected = false;
                try
                {
                    restored.ImportEncryptedFromFile(tempEnc, "WrongPassphrase");
                }
                catch
                {
                    wrongPassRejected = true;
                }
                Assert(wrongPassRejected, "Wrong passphrase must fail HMAC/AES authentication");

                // Tamper with ciphertext -> must fail HMAC
                string tampered = raw.Replace("AES-256-CBC+HMAC-SHA256", "AES-256-CBC+HMAC-SHA256").Replace("\"CiphertextBase64\":\"", "\"CiphertextBase64\":\"A");
                File.WriteAllText(tempEnc, tampered);
                bool tamperRejected = false;
                try
                {
                    restored.ImportEncryptedFromFile(tempEnc, "StrongPassphrase!2026");
                }
                catch
                {
                    tamperRejected = true;
                }
                Assert(tamperRejected, "Tampered ciphertext must fail HMAC verification");
            }
            finally
            {
                if (File.Exists(tempEnc)) File.Delete(tempEnc);
                if (File.Exists(tempEnc + ".json")) File.Delete(tempEnc + ".json");
                if (File.Exists(tempEnc + ".restored.json")) File.Delete(tempEnc + ".restored.json");
            }
        }

        private static void TestSystemControlHelpers()
        {
            string file;
            string args;
            SystemControlService.SplitCommandAndArgs("\"C:\\Program Files\\VideoLAN\\VLC\\vlc.exe\" --fullscreen", out file, out args);
            Assert(file == "C:\\Program Files\\VideoLAN\\VLC\\vlc.exe" && args == "--fullscreen", "Quoted exe + args split failed");

            SystemControlService.SplitCommandAndArgs("notepad.exe notes.txt", out file, out args);
            Assert(file == "notepad.exe" && args == "notes.txt", "Unquoted exe + args split failed");

            SystemControlService.SplitCommandAndArgs("calc.exe", out file, out args);
            Assert(file == "calc.exe" && args == string.Empty, "Single exe split failed");

            // Smooth sub-percent accumulation: preserve previous volume without mutating real user volume permanently
            using (var svc = new SystemControlService())
            {
                double original = svc.GetVolume();
                bool wasMuted = svc.GetMuted();
                try
                {
                    svc.SetVolume(0.40, false);
                    double v1 = svc.AdjustVolumeByDelta(0.004, false, true);
                    double v2 = svc.AdjustVolumeByDelta(0.004, false, false);
                    double v3 = svc.AdjustVolumeByDelta(0.004, false, false);
                    AssertNear(v3, 0.412, 0.005, "Sub-percent continuous slide volume must accumulate smoothly");
                }
                finally
                {
                    svc.SetVolume(original, false);
                    if (wasMuted && !svc.GetMuted()) svc.ToggleMute();
                }
            }
        }

        private static void TestHapticDetentBuckets()
        {
            var haptics = new HapticFeedbackService();
            Assert(haptics.EvaluateDetent(0.50, HapticDetentMode.QuartersAndEnds, false), "Should trigger detent at 50%");
            Assert(!haptics.EvaluateDetent(0.51, HapticDetentMode.QuartersAndEnds, false), "Should not re-fire inside same 50% bucket");
            Assert(haptics.EvaluateDetent(0.75, HapticDetentMode.QuartersAndEnds, false), "Should trigger detent at 75%");
        }

        private static void TestAllFourCornersDoubleTapWithHoldSpan()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            var events = new List<CornerTriggeredEventArgs>();
            engine.CornerTriggered += delegate(object s, CornerTriggeredEventArgs e) { events.Add(e); };

            double[][] corners = new double[][]
            {
                new[] { 0.04, 0.04 }, // TopLeft
                new[] { 0.96, 0.04 }, // TopRight
                new[] { 0.04, 0.96 }, // BottomLeft
                new[] { 0.96, 0.96 }  // BottomRight
            };
            PadCorner[] expectedCorners = new[]
            {
                PadCorner.TopLeft,
                PadCorner.TopRight,
                PadCorner.BottomLeft,
                PadCorner.BottomRight
            };

            long t = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                double cx = corners[i][0];
                double cy = corners[i][1];

                // Tap 1 (with slight natural roll)
                engine.ProcessFrame(Frame1(t, cx, cy));
                engine.ProcessFrame(Frame1(t + 60, cx + (cx < 0.5 ? 0.03 : -0.03), cy, false));

                // Tap 2 starts inside 320ms window (t+280), Tick runs at t+390 while finger still down, lifts at t+420!
                engine.ProcessFrame(Frame1(t + 280, cx, cy));
                engine.Tick(t + 390);
                engine.ProcessFrame(Frame1(t + 420, cx, cy + (cy < 0.5 ? 0.03 : -0.03), false));

                t += 1000;
            }

            Assert(events.Count == 4, "Expected all 4 corners to fire DoubleTap, got " + events.Count);
            for (int i = 0; i < 4; i++)
            {
                Assert(events[i].Corner == expectedCorners[i] && events[i].GestureType == CornerGestureType.DoubleTap,
                    "Mismatch for corner " + expectedCorners[i]);
            }
        }

        private static void TestTopAndBottomAspectRimAndWobble()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            engine.Configure(AppProfile.CreateDefault(), new DeadZoneSettings(), 1.0, 0.35, false, false);

            EdgeAction seenTop = EdgeAction.None;
            EdgeAction seenBottom = EdgeAction.None;
            double topTotal = 0.0;
            double bottomTotal = 0.0;

            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e)
            {
                if (e.Edge == PadEdge.Top) { seenTop = e.Action; topTotal += e.DeltaNormalized; }
                if (e.Edge == PadEdge.Bottom) { seenBottom = e.Action; bottomTotal += e.DeltaNormalized; }
            };

            // Top edge starting at Y=0.055 with 0.015 natural vertical wobble while sliding horizontally
            engine.ProcessFrame(Frame1(0, 0.30, 0.055));
            engine.ProcessFrame(Frame1(55, 0.45, 0.070));
            engine.ProcessFrame(Frame1(110, 0.65, 0.060));
            engine.ProcessFrame(Frame1(140, 0.65, 0.060, false));
            Assert(seenTop == EdgeAction.KeyboardBacklight, "Top edge should engage smoothly at Y=0.055");
            AssertNear(topTotal, 0.35, 0.001, "Top edge total delta");

            // Bottom edge starting at Y=0.945 with slight vertical wobble
            engine.ProcessFrame(Frame1(300, 0.30, 0.945));
            engine.ProcessFrame(Frame1(360, 0.45, 0.930));
            engine.ProcessFrame(Frame1(420, 0.60, 0.940));
            engine.ProcessFrame(Frame1(460, 0.60, 0.940, false));
            Assert(seenBottom == EdgeAction.MediaStrip, "Bottom edge should engage smoothly at Y=0.945");
            AssertNear(bottomTotal, 0.30, 0.001, "Bottom edge total delta");
        }

        private static void TestStationaryLongPressAndScrollVertical()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.BottomRightCorner.LongPress = new CornerActionBinding(ShortcutActionType.SendKeyCombo, "Win+D", "Desktop");
            p.RightEdgeAction = EdgeAction.ScrollVertical;
            p.SnapToFivePercent = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            var corners = new List<CornerTriggeredEventArgs>();
            var scrollDeltas = new List<double>();
            engine.CornerTriggered += delegate(object s, CornerTriggeredEventArgs e) { corners.Add(e); };
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e)
            {
                if (e.Action == EdgeAction.ScrollVertical) scrollDeltas.Add(e.DeltaNormalized);
            };

            // Stationary corner hold with no intermediate packets until Tick at 470ms
            engine.ProcessFrame(Frame1(0, 0.96, 0.96));
            engine.Tick(470);
            engine.ProcessFrame(Frame1(490, 0.96, 0.96, false));
            Assert(corners.Count == 1 && corners[0].GestureType == CornerGestureType.LongPress, "Stationary corner LongPress failed");

            // ScrollVertical must stay continuous even when SnapToFivePercent is true
            engine.ProcessFrame(Frame1(700, 0.97, 0.70));
            engine.ProcessFrame(Frame1(750, 0.97, 0.64)); // +0.06 locks
            engine.ProcessFrame(Frame1(780, 0.97, 0.625)); // +0.015 (< 0.05) must still emit smoothly
            engine.ProcessFrame(Frame1(810, 0.97, 0.625, false));
            Assert(scrollDeltas.Count == 2, "Expected continuous ScrollVertical deltas without 5% snapping");
            AssertNear(scrollDeltas[1], 0.015, 0.0001, "ScrollVertical sub-5% delta");
        }

        private static void TestSnapInitialFlushAndMonotonicClock()
        {
            var engine = new GestureEngine(new MockModifierProvider());
            var p = AppProfile.CreateDefault();
            p.SnapToFivePercent = true;
            engine.Configure(p, new DeadZoneSettings(), 1.0, 0.35, false, false);

            var deltas = new List<double>();
            engine.EdgeSlideDelta += delegate(object s, EdgeSlideDeltaEventArgs e) { deltas.Add(e.DeltaNormalized); };

            // First slide travels 0.06 (crosses 0.05 immediately on lock!)
            engine.ProcessFrame(Frame1(0, 0.97, 0.80));
            engine.ProcessFrame(Frame1(50, 0.97, 0.74));
            engine.ProcessFrame(Frame1(90, 0.97, 0.74, false));

            Assert(deltas.Count == 1, "Expected 1 initial snap emission on lock");
            AssertNear(deltas[0], 0.05, 0.0001, "Expected 0.05 flushed immediately when lock travel >= 5%");

            long t1 = NativeMethods.GetMonotonicMs();
            long t2 = NativeMethods.GetMonotonicMs();
            Assert(t2 >= t1 && t1 >= 0, "Monotonic clock must be non-negative and non-decreasing");
        }
    }
}
