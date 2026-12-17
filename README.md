# BrinkPad — Tactile Edge & Corner Controls for Windows Precision Touchpads

[![Build, Test & Verify Integrity on main](../../actions/workflows/build-and-test.yml/badge.svg)](../../actions/workflows/build-and-test.yml)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0ea5e9)
![Runtime](https://img.shields.io/badge/Runtime-.NET%20Framework%204.8%20(Built--in)-38bdf8)
![Tests](https://img.shields.io/badge/Unit%20Tests-18%20Passing-10b981)

**BrinkPad** transforms the outer edges and corners of any Windows 10/11 **Precision Touchpad** into tactile hardware-style controls—complete with glowing on-screen edge/corner overlays, an exact percentage HUD, pointer-hold while sliding, DDC/CI external monitor support, SMTC media scrubbing (`±10s` from the current track position + quick-swipe track skip), per-app profiles, and **AES-256 + HMAC-SHA256** encrypted config backups.

![BrinkPad Desktop UI Overview](docs/dashboard_ui_overview.png)

---

## Gesture & Cursor-Protection Map

BrinkPad keeps **91% of your touchpad completely clear** for normal pointing, tapping, dragging, and multi-finger Windows gestures. Edge slides activate strictly inside the **outer 4.5% rim** (`10% × 10%` corners), require axis-locked movement (`>= 45 ms`, `>= 2.2×` along-edge ratio), and immediately release back to normal cursor control if your finger moves inward.

![BrinkPad Touchpad Edge & Corner Gestures Map](docs/brinkpad_gestures_guide.png)

### Default Edge & Corner Controls

| Zone | Gesture | Action | Key Capabilities |
|---|---|---|---|
| **Right Edge** | Slide Up / Down | **Master Volume** | WASAPI auto-tracking across headphones/Bluetooth/HDMI, smooth sub-percent precision, optional **Swap Sides**, **Snap to 5%**, **Precise (`0.35×`)** |
| **Left Edge** | Slide Up / Down | **Display Brightness** | Built-in laptop panel via **WMI** + external monitors under the pointer via **DDC/CI (`VCP 0x10`)** |
| **Top Edge** | Slide Left / Right | **Keyboard Backlight** | Standard Windows **HID LampArray (`0x59/0x01`)** with graceful virtual HUD fallback on OEM EC laptops |
| **Bottom Edge** | Slow Drag / Quick Swipe | **Media Strip** | **Slow slide:** steps **±10 seconds** from live current track timestamp; **Quick swipe (`<= 230 ms`):** skips **Previous / Next Track**; supports **Reverse direction** |
| **Top-Left Corner** | Double-Tap *(+ Single / Long Press)* | **Focus / Notification Panel** | `Win+N` on Windows 11, `Win+A` on Windows 10 |
| **Top-Right Corner** | Double-Tap *(+ Single / Long Press)* | **Mute / Unmute Audio** | Instant WASAPI mute toggle |
| **Bottom-Left Corner** | Double-Tap *(+ Single / Long Press)* | **Play / Pause Media** | SMTC session control + `VK_MEDIA_PLAY_PAUSE` fallback |
| **Bottom-Right Corner** | Double-Tap *(+ Single / Long Press)* | **Lock Screen** | Instant `LockWorkStation()` (`Win+L`) |

Every corner independently supports **Single Tap**, **Double Tap**, and **Long Press**, assignable to built-in actions, **Launch App** (with args), **PowerShell Commands**, **URL Schemes**, or **Virtual Key Combos** (`Win+D`, `Ctrl+Alt+Tab`, etc.).

---

## Pro Features & Architecture

![BrinkPad System Architecture & Encryption Pipeline](docs/architecture_pipeline.png)

- **Per-App Profiles & Fullscreen Guard:** Automatically switches edge/corner mappings or disables gestures inside apps like `figma`, `blender`, `photoshop`, `vlc`, or fullscreen games.
- **Pointer Hold While Sliding:** Freezes hardware `WM_MOUSEMOVE` via `WH_MOUSE_LL` while sliding an edge (with optional blank cursor hide, `Escape` instant unfreeze, and `450 ms` watchdog safety timeout).
- **Quick System Tray Popover:** One-click **Pause for 15m / 1h / Until Wake / Indefinitely**, manual profile selector, and live sliders.
- **Adaptive Visual Overlay:** Click-through (`WS_EX_TRANSPARENT`) layered WPF edge glow & HUD following the pointer's active monitor with Per-Monitor V2 DPI scaling, Windows accent color sync, and Dark Mode auto-dimming.
- **Encrypted Configs & Integrity Verification:**
  - Export/import passphrase-protected **`.brinkenc`** backups encrypted with **AES-256-CBC + HMAC-SHA256** (`100,000`-round PBKDF2-SHA256 key derivation + embedded SHA-256 digest).
  - Repository-wide **`CHECKSUMS.sha256`** verified automatically by GitHub Actions on `main`.
- **Zero External Dependencies:** Targets built-in Windows **.NET Framework 4.8** + OS `WinMetadata` (`MSBuild.exe` included on Windows 10/11).

Read [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the complete module-by-module engineering breakdown.

---

## Quick Start (100% Portable)

1. Clone or download this repository anywhere on a Windows 10/11 (x64) laptop.
2. **Build & Run:** Double-click **`Start-BrinkPad.bat`** (auto-builds `BrinkPad.exe` on first run and starts in the system tray; pass `--settings` to open Settings immediately).
3. **Add to Windows Startup (Optional):** Double-click **`Enable-Startup.bat`** so **`BrinkPad`** appears by name and icon in **Task Manager → Startup apps** (toggleable there anytime; run **`Disable-Startup.bat`** to unregister).
4. **Rebuild & Run Automated Tests:** Double-click **`Build-And-Test.bat`**, or run from PowerShell:
   ```powershell
   & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" "BrinkPad\BrinkPad.csproj" /t:Rebuild /p:Configuration=Release /p:Platform=x64
   powershell -NoProfile -ExecutionPolicy Bypass -File Tests\Run-Tests.ps1
   ```

> **Windows Security Note:** If downloaded as a ZIP, unblock the archive before extracting. On PCs where Windows 11 **Smart App Control** is enforced, locally compiled unsigned `.exe` files must either be signed with a trusted code-signing certificate or run with Smart App Control turned off.
