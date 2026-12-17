# BrinkPad — System Architecture & Technical Reference

This document details the architecture, folder layout, Windows OS integration boundaries, gesture state machine, and cryptographic protection layer of **BrinkPad**.

![System Architecture & Encryption Flow](architecture_pipeline.png)

---

## 1. Repository & Module Map

```text
.
├── .github/workflows/build-and-test.yml   # GitHub Actions CI on main (checksum verify + MSBuild + 18 tests)
├── .gitattributes                         # Deterministic CRLF/LF line endings for cross-machine SHA-256 parity
├── .gitignore                             # Excludes build intermediates (bin/, obj/, *.pdb) & local secrets
├── CHECKSUMS.sha256                       # SHA-256 integrity manifest for all tracked project files
├── BrinkPad.sln                           # Visual Studio / MSBuild solution
├── Start-BrinkPad.bat                     # Portable auto-build & tray launcher
├── Enable-Startup.bat                     # Portable Windows Task Manager startup registration
├── Disable-Startup.bat                    # Clean removal from Windows startup
├── Build-And-Test.bat                     # Portable Release|x64 rebuild + unit test runner
├── README.md                              # Project overview & quick start
├── docs/
│   ├── ARCHITECTURE.md                    # This technical reference
│   ├── brinkpad_gestures_guide.png        # Touch zone, corner & cursor-protection diagram
│   ├── dashboard_ui_overview.png          # UI dashboard, tray popover & screen HUD overview
│   └── architecture_pipeline.png          # Pipeline, cryptography & CI workflow diagram
├── BrinkPad/
│   ├── BrinkPad.csproj                    # WPF .NET Framework 4.8 project (zero external NuGet deps)
│   ├── App.xaml / App.xaml.cs             # Single-instance mutex, wake-to-settings event, lifecycle, watchdog
│   ├── app.manifest                       # Per-Monitor V2 DPI awareness & asInvoker execution level
│   ├── Properties/AssemblyInfo.cs         # PE metadata for Task Manager Startup Apps display
│   ├── Resources/BrinkPad.ico             # Multi-resolution tray & executable icon
│   ├── Models/
│   │   ├── GestureModels.cs               # Enums, TouchFrame, EventArgs, MediaTimelineMath
│   │   └── ProfileConfig.cs               # AppProfile, DeadZoneSettings, ThemeSettings, BrinkConfig
│   ├── Input/
│   │   ├── NativeMethods.cs               # x64-aligned Win32 P/Invoke structs (RID_DEVICE_INFO Size=32, HIDP_*)
│   │   ├── PrecisionTouchpadReader.cs     # Raw Input (0x0D/0x05) & hid.dll preparsed multi-contact parser
│   │   ├── PointerHoldController.cs       # WH_MOUSE_LL movement suppressor + safe SPI_SETCURSORS restore
│   │   ├── ModifierAndAppMonitor.cs       # Async modifier checks + SetWinEventHook foreground/fullscreen tracker
│   │   └── GestureEngine.cs               # Deterministic edge/corner/palm/axis-lock state machine
│   ├── Services/
│   │   ├── ProfileStore.cs                # JSON persistence, v1->v2 migration, startup & portable seed support
│   │   ├── ConfigCryptoService.cs         # AES-256-CBC + HMAC-SHA256 (.brinkenc), PBKDF2-SHA256, DPAPI, SHA-256
│   │   ├── SystemControlService.cs        # WASAPI active audio tracking, smooth sub-percent volume, key chords
│   │   ├── DDCBrightnessService.cs        # WMI internal panel + coalesced background dxva2.dll DDC/CI (VCP 0x10)
│   │   ├── MediaControlService.cs         # Windows SMTC live +/-10s step seek + quick-swipe track skip
│   │   ├── KeyboardBacklightService.cs    # HID LampArray (0x59/0x01) probe + virtual HUD fallback
│   │   └── HapticFeedbackService.cs       # HID Simple Haptics (0x0E/0x01) probe + detent evaluator
│   └── UI/
│       ├── EdgeOverlayWindow.xaml(.cs)    # WS_EX_TRANSPARENT click-through layered monitor overlay & HUD
│       ├── TrayPopoverWindow.xaml(.cs)    # Quick pause timers (15m/1h/Wake), profile picker & sliders
│       ├── SettingsWindow.xaml(.cs)       # Tabbed settings, live touchpad visualizer/simulator & diagnostics
│       └── TrayIconManager.cs             # NotifyIcon menu & status tooltip manager
└── Tests/
    ├── BrinkPad.Tests.cs                  # 18 automated unit tests covering gesture math, audio & crypto
    └── Run-Tests.ps1                      # Zero-dependency PowerShell + C# compilation test runner
```

---

## 2. Precision Touchpad Ingestion & Gesture Protection

1. **Raw Input Registration:** `PrecisionTouchpadReader` creates a message-only `HwndSource` (`HWND_MESSAGE`) and calls `RegisterRawInputDevices` with `UsagePage = 0x0D` (`Digitizers`), `Usage = 0x05` (`Touch Pad`), and `RIDEV_INPUTSINK | RIDEV_DEVNOTIFY`.
2. **HID Report Parsing:** Per-device `PHIDP_PREPARSED_DATA` is cached and inspected via `hid.dll` (`HidP_GetCaps`, `HidP_GetButtonCaps`, `HidP_GetValueCaps`). Both single-packet and hybrid multi-packet PTP reports are normalized to `[0.0 .. 1.0]` across `X` and `Y`.
3. **Non-Intrusive Edge & Corner Filtering (`GestureEngine`):**
   - **Outer-Rim Only:** Default `EdgeWidthRatio = 0.045` (`4.5%` outer rim) and `CornerZoneRatio = 0.10` (`10% × 10%` corners) keep `91%` of the pad surface dedicated exclusively to standard pointing, tapping, and dragging.
   - **Axis-Lock & Dwell:** Requires `45 ms` dwell, `4.5%` along-edge travel, and `>= 2.2×` edge-vs-inward velocity before locking a slide.
   - **Inward Escape Guard:** Any touch starting near an edge that moves inward toward the pad interior immediately drops out to normal cursor movement.
   - **Palm & Multi-Finger Shield:** Rejects `ContactCount > 1`, firmware `Confidence == false`, or oversized contacts (`> MaxPalmContactSize`).
4. **Pointer Hold Failsafes (`PointerHoldController`):** Suppresses hardware `WM_MOUSEMOVE` via `WH_MOUSE_LL` only while actively sliding, auto-releasing on `Escape`, `450 ms` missing-heartbeat timeout, multi-finger contact, or app exit.

---

## 3. Hardware Control & OS Boundaries

| Subsystem | Documented Windows API | Graceful Degradation / OS Behavior |
|---|---|---|
| **Master Volume & Mute** | Core Audio WASAPI (`IMMDeviceEnumerator`, `IAudioEndpointVolume`) | Tracks `eConsole` endpoint ID dynamically across headphone/Bluetooth/HDMI changes; accumulates fractional deltas smoothly; falls back to `VK_VOLUME_*`. |
| **Built-In Brightness** | WMI `root\wmi` (`WmiMonitorBrightnessMethods`) | Smooth continuous anchor updates `0..100` panel brightness. |
| **External Brightness** | `dxva2.dll` (`GetPhysicalMonitorsFromHMONITOR`, `SetVCPFeature` VCP `0x10`) | Runs on a coalesced ~20 Hz background thread so I2C latency never stalls touch input. |
| **Media Strip** | WinRT SMTC (`GlobalSystemMediaTransportControlsSessionManager`) | Computes live track timestamp (`Position + (UtcNow - LastUpdatedTime)`) so slow drags step `±10s` from the current point; quick swipes (`<= 230 ms`) skip tracks; falls back to `VK_LEFT`/`VK_RIGHT` & `VK_MEDIA_*`. |
| **Keyboard Backlight** | HID LampArray (`UsagePage 0x59 / Usage 0x01`) | Falls back to virtual HUD level on laptops with proprietary OEM EC/ACPI lighting. |
| **Haptic Feedback** | HID Simple Haptics (`UsagePage 0x0E / Usage 0x01`) | Falls back to visual detents or optional synthesized click tick on mechanical clickpads. |
| **Modifier Gating** | `GetAsyncKeyState` (`Ctrl`, `Alt`, `Shift`, `Win`) | Windows laptop EC firmware traps `Fn` locally; `Ctrl` / `Alt` provide reliable OS modifier gating. |

---

## 4. Configuration Encryption & Integrity (`ConfigCryptoService`)

- **Authenticated Encrypted Exports (`.brinkenc`):**
  - Uses `Rfc2898DeriveBytes` (**PBKDF2-SHA256**, `100,000` iterations, random 128-bit salt) to derive separate 256-bit AES encryption and 256-bit HMAC keys.
  - Encrypts JSON configuration with **AES-256-CBC** (random 128-bit IV, PKCS7) and signs `(salt || iv || ciphertext)` with **HMAC-SHA256** (Encrypt-then-MAC, verified via constant-time `FixedTimeEquals` before decryption).
  - Embeds a **SHA-256** plaintext digest inside the JSON envelope to verify end-to-end payload integrity.
- **Repository Checksums (`CHECKSUMS.sha256`):** Every tracked file's SHA-256 digest is verified on `main` by `.github/workflows/build-and-test.yml`.
