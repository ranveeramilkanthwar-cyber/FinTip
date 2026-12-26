using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using FinTip.Models;
using Microsoft.Win32;

namespace FinTip.Services
{
    /// <summary>
    /// Handles JSON persistence (%AppData%\FinTip\config.json), Export/Import config,
    /// per-app profile matching, and Windows auto-start registration.
    /// </summary>
    public sealed class ProfileStore
    {
        private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string StartupValueName = "FinTip";

        private readonly string _configPath;

        public FinTipConfig Config { get; private set; }

        public string ConfigPath
        {
            get { return _configPath; }
        }

        public ProfileStore()
            : this(ResolveDefaultConfigPath())
        {
        }

        public ProfileStore(string configPath)
        {
            _configPath = configPath;
            Config = FinTipConfig.CreateDefault();
        }

        private static string ResolveDefaultConfigPath()
        {
            // Portable mode: if fintip.portable.json sits next to the exe (or folder root), use it directly.
            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? string.Empty;
            string portableLocal = Path.Combine(baseDir, "fintip.portable.json");
            if (File.Exists(portableLocal))
            {
                return portableLocal;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FinTip", "config.json");
        }

        public void Load()
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    // Optional portable seed file when distributing pre-configured presets
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? string.Empty;
                    string seedPath = Path.Combine(baseDir, "fintip.default.json");
                    if (File.Exists(seedPath))
                    {
                        string seedJson = File.ReadAllText(seedPath, Encoding.UTF8);
                        Config = DeserializeConfig(seedJson);
                        MigrateLegacyConfig(Config);
                        EnsureValidConfig(Config);
                    }
                    else
                    {
                        Config = FinTipConfig.CreateDefault();
                    }
                    Save();
                    return;
                }

                string json = File.ReadAllText(_configPath, Encoding.UTF8);
                Config = DeserializeConfig(json);
                bool migrated = MigrateLegacyConfig(Config);
                EnsureValidConfig(Config);
                if (migrated) Save();
            }
            catch
            {
                Config = FinTipConfig.CreateDefault();
            }
        }

        public void Save()
        {
            EnsureValidConfig(Config);
            string dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = SerializeConfig(Config);
            File.WriteAllText(_configPath, json, Encoding.UTF8);
        }

        public void ExportToFile(string path)
        {
            EnsureValidConfig(Config);
            string json = SerializeConfig(Config);
            File.WriteAllText(path, json, Encoding.UTF8);
        }

        public void ExportEncryptedToFile(string path, string passphrase)
        {
            EnsureValidConfig(Config);
            string json = SerializeConfig(Config);
            string envelope = ConfigCryptoService.EncryptWithPassphrase(json, passphrase);
            File.WriteAllText(path, envelope, Encoding.UTF8);
        }

        public void ImportFromFile(string path)
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var imported = DeserializeConfig(json);
            EnsureValidConfig(imported);
            Config = imported;
            Save();
        }

        public void ImportEncryptedFromFile(string path, string passphrase)
        {
            string envelope = File.ReadAllText(path, Encoding.UTF8);
            string json = ConfigCryptoService.DecryptWithPassphrase(envelope, passphrase);
            var imported = DeserializeConfig(json);
            EnsureValidConfig(imported);
            Config = imported;
            Save();
        }

        public string ComputeConfigSha256()
        {
            EnsureValidConfig(Config);
            return ConfigCryptoService.ComputeSha256Hex(SerializeConfig(Config));
        }

        public static string SerializeConfig(FinTipConfig cfg)
        {
            var serializer = new DataContractJsonSerializer(typeof(FinTipConfig));
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, cfg);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static FinTipConfig DeserializeConfig(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return FinTipConfig.CreateDefault();
            }

            var serializer = new DataContractJsonSerializer(typeof(FinTipConfig));
            var bytes = Encoding.UTF8.GetBytes(json);
            using (var ms = new MemoryStream(bytes))
            {
                var parsed = serializer.ReadObject(ms) as FinTipConfig;
                return parsed ?? FinTipConfig.CreateDefault();
            }
        }

        /// <summary>
        /// Resolves the effective AppProfile given the current foreground process name
        /// (without .exe) and whether auto-switching is active.
        /// </summary>
        public AppProfile ResolveEffectiveProfile(string foregroundProcessName)
        {
            EnsureValidConfig(Config);

            if (Config.AutoSwitchAppProfiles && !string.IsNullOrWhiteSpace(foregroundProcessName))
            {
                string target = foregroundProcessName.Trim().ToLowerInvariant();
                if (target.EndsWith(".exe"))
                {
                    target = target.Substring(0, target.Length - 4);
                }

                for (int i = 0; i < Config.Profiles.Count; i++)
                {
                    var p = Config.Profiles[i];
                    if (string.IsNullOrWhiteSpace(p.ProcessPatterns)) continue;

                    string[] patterns = p.ProcessPatterns.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int k = 0; k < patterns.Length; k++)
                    {
                        string pat = patterns[k].Trim().ToLowerInvariant();
                        if (pat.EndsWith(".exe")) pat = pat.Substring(0, pat.Length - 4);
                        if (!string.IsNullOrEmpty(pat) && string.Equals(pat, target, StringComparison.OrdinalIgnoreCase))
                        {
                            return p;
                        }
                    }
                }
            }

            for (int i = 0; i < Config.Profiles.Count; i++)
            {
                if (string.Equals(Config.Profiles[i].Id, Config.ActiveManualProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    return Config.Profiles[i];
                }
            }

            return Config.Profiles[0];
        }

        public static bool SetLaunchAtStartup(bool enable, string executablePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (key == null) return false;
                    if (enable && !string.IsNullOrEmpty(executablePath))
                    {
                        key.SetValue(StartupValueName, "\"" + executablePath + "\"");
                        using (var approved = Registry.CurrentUser.CreateSubKey(StartupApprovedKey))
                        {
                            if (approved != null)
                            {
                                approved.SetValue(StartupValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
                            }
                        }
                    }
                    else
                    {
                        if (key.GetValue(StartupValueName) != null)
                        {
                            key.DeleteValue(StartupValueName, false);
                        }
                        using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey, true))
                        {
                            if (approved != null && approved.GetValue(StartupValueName) != null)
                            {
                                approved.DeleteValue(StartupValueName, false);
                            }
                        }
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsLaunchAtStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, false))
                {
                    if (key == null || key.GetValue(StartupValueName) == null) return false;
                }
                using (var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey, false))
                {
                    if (approved != null)
                    {
                        var raw = approved.GetValue(StartupValueName) as byte[];
                        if (raw != null && raw.Length > 0 && raw[0] == 3)
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// If the user already registered FinTip for startup and later moved the folder
        /// to a new drive/directory, updates the Run path to the running exe while preserving
        /// Task Manager's Enabled/Disabled StartupApproved state.
        /// </summary>
        public static void RefreshMovedStartupPathIfRegistered(string currentExecutablePath)
        {
            if (string.IsNullOrEmpty(currentExecutablePath)) return;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (key == null) return;
                    var existing = key.GetValue(StartupValueName) as string;
                    if (string.IsNullOrWhiteSpace(existing)) return;

                    string clean = existing.Trim().Trim('"');
                    if (!File.Exists(clean) && !string.Equals(clean, currentExecutablePath, StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(StartupValueName, "\"" + currentExecutablePath + "\"");
                    }
                }
            }
            catch { }
        }

        private static bool MigrateLegacyConfig(FinTipConfig cfg)
        {
            if (cfg == null || cfg.ConfigVersion >= 3) return false;

            if (cfg.ConfigVersion < 2)
            {
                // Upgrade v1 wide thresholds to non-intrusive outer-rim defaults
                if (cfg.DeadZones == null)
                {
                    cfg.DeadZones = new DeadZoneSettings();
                }
                else
                {
                    if (Math.Abs(cfg.DeadZones.EdgeWidthRatio - 0.09) < 0.001) cfg.DeadZones.EdgeWidthRatio = 0.045;
                    if (Math.Abs(cfg.DeadZones.CornerZoneRatio - 0.16) < 0.001) cfg.DeadZones.CornerZoneRatio = 0.10;
                    if (Math.Abs(cfg.DeadZones.SlideActivationTravel - 0.025) < 0.001) cfg.DeadZones.SlideActivationTravel = 0.045;
                    if (Math.Abs(cfg.DeadZones.AxisLockRatio - 1.6) < 0.001) cfg.DeadZones.AxisLockRatio = 2.2;
                    if (cfg.DeadZones.DwellThresholdMs == 35) cfg.DeadZones.DwellThresholdMs = 45;
                    if (Math.Abs(cfg.DeadZones.CornerMaxJitter - 0.06) < 0.001) cfg.DeadZones.CornerMaxJitter = 0.045;
                }
            }

            if (cfg.ConfigVersion < 3)
            {
                // Slightly increase default normal & precise sliding sensitivity
                if (Math.Abs(cfg.NormalSensitivity - 1.0) < 0.001) cfg.NormalSensitivity = 1.30;
                if (Math.Abs(cfg.PreciseSensitivity - 0.35) < 0.001) cfg.PreciseSensitivity = 0.50;
            }

            cfg.ConfigVersion = 3;
            return true;
        }

        private static void EnsureValidConfig(FinTipConfig cfg)
        {
            if (cfg == null) return;
            if (cfg.DeadZones == null) cfg.DeadZones = new DeadZoneSettings();
            if (cfg.Theme == null) cfg.Theme = new ThemeSettings();
            if (cfg.Profiles == null) cfg.Profiles = new List<AppProfile>();
            if (cfg.Profiles.Count == 0) cfg.Profiles.Add(AppProfile.CreateDefault());
            if (string.IsNullOrEmpty(cfg.ActiveManualProfileId)) cfg.ActiveManualProfileId = cfg.Profiles[0].Id;

            for (int i = 0; i < cfg.Profiles.Count; i++)
            {
                var p = cfg.Profiles[i];
                if (p.TopLeftCorner == null) p.TopLeftCorner = new CornerGestureMap();
                if (p.TopRightCorner == null) p.TopRightCorner = new CornerGestureMap();
                if (p.BottomLeftCorner == null) p.BottomLeftCorner = new CornerGestureMap();
                if (p.BottomRightCorner == null) p.BottomRightCorner = new CornerGestureMap();
            }
        }
    }
}
