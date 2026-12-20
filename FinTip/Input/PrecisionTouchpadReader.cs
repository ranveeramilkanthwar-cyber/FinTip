using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using FinTip.Models;

namespace FinTip.Input
{
    public interface ITouchpadInputSource : IDisposable
    {
        event EventHandler<TouchFrame> FrameReceived;
        bool IsAttached { get; }
        string DeviceName { get; }
        int MaxContacts { get; }
        int LogicalMaxX { get; }
        int LogicalMaxY { get; }
        bool HasConfidenceFlag { get; }
        bool HasWidthHeight { get; }
        void InjectSimulatedFrame(TouchFrame frame);
    }

    /// <summary>
    /// Reads Windows Precision Touchpad HID reports (UsagePage 0x0D / Usage 0x05)
    /// via Win32 Raw Input (RIDEV_INPUTSINK) and hid.dll preparsed capabilities.
    /// </summary>
    public sealed class PrecisionTouchpadReader : ITouchpadInputSource
    {
        private sealed class ContactLinkCaps
        {
            public ushort LinkCollection;
            public byte ReportId;
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
            public bool HasWidth;
            public int MinWidth;
            public int MaxWidth;
            public bool HasHeight;
            public int MinHeight;
            public int MaxHeight;
            public bool HasContactId;
            public bool HasTipSwitch;
            public bool HasConfidence;
        }

        private sealed class CachedHidDevice : IDisposable
        {
            public IntPtr DeviceHandle;
            public string DevicePath;
            public IntPtr PreparsedDataPtr;
            public NativeMethods.HIDP_CAPS Caps;
            public Dictionary<byte, List<ContactLinkCaps>> ContactLinksByReportId = new Dictionary<byte, List<ContactLinkCaps>>();
            public byte ContactCountReportId;
            public ushort ContactCountLinkCollection;
            public bool HasContactCount;
            public ushort ScanTimeLinkCollection;
            public bool HasScanTime;
            public int MaxX;
            public int MaxY;
            public bool HasConfidence;
            public bool HasWidthHeight;
            public int MaxContacts;

            // Multi-packet hybrid frame accumulator
            public int PendingExpectedCount;
            public uint PendingScanTime;
            public bool HasPendingScanTime;
            public List<TouchContact> PendingContacts = new List<TouchContact>();

            public void Dispose()
            {
                if (PreparsedDataPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(PreparsedDataPtr);
                    PreparsedDataPtr = IntPtr.Zero;
                }
            }
        }

        private readonly Dictionary<IntPtr, CachedHidDevice> _devices = new Dictionary<IntPtr, CachedHidDevice>();
        private HwndSource _hwndSource;
        private bool _registered;
        private bool _disposed;

        public event EventHandler<TouchFrame> FrameReceived;

        public bool IsAttached { get; private set; }
        public string DeviceName { get; private set; }
        public int MaxContacts { get; private set; }
        public int LogicalMaxX { get; private set; }
        public int LogicalMaxY { get; private set; }
        public bool HasConfidenceFlag { get; private set; }
        public bool HasWidthHeight { get; private set; }

        public PrecisionTouchpadReader()
        {
            DeviceName = "Not detected";
            RefreshDeviceProbe();
        }

        public bool StartListening()
        {
            if (_disposed || _registered) return _registered;

            var parameters = new HwndSourceParameters("FinTipRawInputSink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE
            };
            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);

            var rid = new NativeMethods.RAWINPUTDEVICE[1];
            rid[0].usUsagePage = NativeMethods.HID_USAGE_PAGE_DIGITIZER;
            rid[0].usUsage = NativeMethods.HID_USAGE_DIGITIZER_TOUCH_PAD;
            rid[0].dwFlags = NativeMethods.RIDEV_INPUTSINK | NativeMethods.RIDEV_DEVNOTIFY;
            rid[0].hwndTarget = _hwndSource.Handle;

            _registered = NativeMethods.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICE)));
            RefreshDeviceProbe();
            return _registered;
        }

        public void RefreshDeviceProbe()
        {
            uint count = 0;
            uint itemSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICELIST));
            NativeMethods.GetRawInputDeviceList(null, ref count, itemSize);
            if (count == 0) return;

            var list = new NativeMethods.RAWINPUTDEVICELIST[count];
            if (NativeMethods.GetRawInputDeviceList(list, ref count, itemSize) == unchecked((uint)-1))
            {
                return;
            }

            foreach (var item in list)
            {
                if (item.dwType != NativeMethods.RIM_TYPEHID) continue;
                uint infoSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RID_DEVICE_INFO));
                var info = new NativeMethods.RID_DEVICE_INFO { cbSize = infoSize };
                IntPtr infoPtr = Marshal.AllocHGlobal((int)infoSize);
                try
                {
                    Marshal.StructureToPtr(info, infoPtr, false);
                    uint queried = infoSize;
                    if (NativeMethods.GetRawInputDeviceInfo(item.hDevice, NativeMethods.RIDI_DEVICEINFO, infoPtr, ref queried) == unchecked((uint)-1))
                    {
                        continue;
                    }
                    info = (NativeMethods.RID_DEVICE_INFO)Marshal.PtrToStructure(infoPtr, typeof(NativeMethods.RID_DEVICE_INFO));
                    if (info.hid.usUsagePage == NativeMethods.HID_USAGE_PAGE_DIGITIZER &&
                        info.hid.usUsage == NativeMethods.HID_USAGE_DIGITIZER_TOUCH_PAD)
                    {
                        var cached = EnsureDeviceCached(item.hDevice);
                        if (cached != null)
                        {
                            IsAttached = true;
                            DeviceName = string.IsNullOrEmpty(cached.DevicePath)
                                ? string.Format("HID Touchpad (VID_{0:X4} PID_{1:X4})", info.hid.dwVendorId, info.hid.dwProductId)
                                : cached.DevicePath;
                            MaxContacts = Math.Max(MaxContacts, cached.MaxContacts);
                            LogicalMaxX = Math.Max(LogicalMaxX, cached.MaxX);
                            LogicalMaxY = Math.Max(LogicalMaxY, cached.MaxY);
                            HasConfidenceFlag = HasConfidenceFlag || cached.HasConfidence;
                            HasWidthHeight = HasWidthHeight || cached.HasWidthHeight;
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(infoPtr);
                }
            }
        }

        public void InjectSimulatedFrame(TouchFrame frame)
        {
            if (frame == null) return;
            var handler = FrameReceived;
            if (handler != null)
            {
                handler(this, frame);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_INPUT)
            {
                ProcessRawInput(lParam);
            }
            else if (msg == NativeMethods.WM_INPUT_DEVICE_CHANGE)
            {
                RefreshDeviceProbe();
            }
            return IntPtr.Zero;
        }

        private void ProcessRawInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTHEADER));
            NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, null, ref size, headerSize);
            if (size <= headerSize + 8) return;

            var buffer = new byte[size];
            if (NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, buffer, ref size, headerSize) != size)
            {
                return;
            }

            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            NativeMethods.RAWINPUTHEADER header;
            try
            {
                header = (NativeMethods.RAWINPUTHEADER)Marshal.PtrToStructure(pin.AddrOfPinnedObject(), typeof(NativeMethods.RAWINPUTHEADER));
            }
            finally
            {
                pin.Free();
            }

            if (header.dwType != NativeMethods.RIM_TYPEHID) return;

            int dwSizeHid = BitConverter.ToInt32(buffer, (int)headerSize);
            int dwCount = BitConverter.ToInt32(buffer, (int)headerSize + 4);
            if (dwSizeHid <= 0 || dwCount <= 0) return;

            var device = EnsureDeviceCached(header.hDevice);
            if (device == null) return;

            int payloadOffset = (int)headerSize + 8;
            for (int r = 0; r < dwCount; r++)
            {
                int offset = payloadOffset + r * dwSizeHid;
                if (offset + dwSizeHid > buffer.Length) break;

                var report = new byte[dwSizeHid];
                Buffer.BlockCopy(buffer, offset, report, 0, dwSizeHid);
                ParseHidReport(device, report);
            }
        }

        private CachedHidDevice EnsureDeviceCached(IntPtr hDevice)
        {
            CachedHidDevice cached;
            if (_devices.TryGetValue(hDevice, out cached))
            {
                return cached;
            }

            uint preparsedSize = 0;
            NativeMethods.GetRawInputDeviceInfo(hDevice, NativeMethods.RIDI_PREPARSEDDATA, IntPtr.Zero, ref preparsedSize);
            if (preparsedSize == 0) return null;

            IntPtr preparsedPtr = Marshal.AllocHGlobal((int)preparsedSize);
            uint copiedSize = preparsedSize;
            if (NativeMethods.GetRawInputDeviceInfo(hDevice, NativeMethods.RIDI_PREPARSEDDATA, preparsedPtr, ref copiedSize) == unchecked((uint)-1))
            {
                Marshal.FreeHGlobal(preparsedPtr);
                return null;
            }

            NativeMethods.HIDP_CAPS caps;
            if (NativeMethods.HidP_GetCaps(preparsedPtr, out caps) != NativeMethods.HIDP_STATUS_SUCCESS)
            {
                Marshal.FreeHGlobal(preparsedPtr);
                return null;
            }

            if (caps.UsagePage != NativeMethods.HID_USAGE_PAGE_DIGITIZER ||
                caps.Usage != NativeMethods.HID_USAGE_DIGITIZER_TOUCH_PAD)
            {
                Marshal.FreeHGlobal(preparsedPtr);
                return null;
            }

            var dev = new CachedHidDevice
            {
                DeviceHandle = hDevice,
                PreparsedDataPtr = preparsedPtr,
                Caps = caps,
                DevicePath = ReadDevicePath(hDevice)
            };

            ushort btnLen = caps.NumberInputButtonCaps;
            var btnCaps = btnLen > 0 ? new NativeMethods.HIDP_BUTTON_CAPS[btnLen] : new NativeMethods.HIDP_BUTTON_CAPS[0];
            if (btnLen > 0)
            {
                NativeMethods.HidP_GetButtonCaps(NativeMethods.HIDP_REPORT_TYPE.HidP_Input, btnCaps, ref btnLen, preparsedPtr);
            }

            ushort valLen = caps.NumberInputValueCaps;
            var valCaps = valLen > 0 ? new NativeMethods.HIDP_VALUE_CAPS[valLen] : new NativeMethods.HIDP_VALUE_CAPS[0];
            if (valLen > 0)
            {
                NativeMethods.HidP_GetValueCaps(NativeMethods.HIDP_REPORT_TYPE.HidP_Input, valCaps, ref valLen, preparsedPtr);
            }

            var linkMap = new Dictionary<long, ContactLinkCaps>();
            Func<byte, ushort, ContactLinkCaps> getOrAddLink = delegate(byte reportId, ushort lc)
            {
                long key = ((long)reportId << 16) | lc;
                ContactLinkCaps entry;
                if (!linkMap.TryGetValue(key, out entry))
                {
                    entry = new ContactLinkCaps { ReportId = reportId, LinkCollection = lc };
                    linkMap[key] = entry;
                }
                return entry;
            };

            for (int i = 0; i < btnCaps.Length; i++)
            {
                var bc = btnCaps[i];
                if (bc.UsagePage != NativeMethods.HID_USAGE_PAGE_DIGITIZER) continue;
                ushort uMin = bc.IsRange ? bc.UsageMin : bc.Usage;
                ushort uMax = bc.IsRange ? bc.UsageMax : bc.Usage;
                if (uMin <= NativeMethods.HID_USAGE_DIGITIZER_TIP_SWITCH && uMax >= NativeMethods.HID_USAGE_DIGITIZER_TIP_SWITCH)
                {
                    getOrAddLink(bc.ReportID, bc.LinkCollection).HasTipSwitch = true;
                }
                if (uMin <= NativeMethods.HID_USAGE_DIGITIZER_CONFIDENCE && uMax >= NativeMethods.HID_USAGE_DIGITIZER_CONFIDENCE)
                {
                    getOrAddLink(bc.ReportID, bc.LinkCollection).HasConfidence = true;
                    dev.HasConfidence = true;
                }
            }

            for (int i = 0; i < valCaps.Length; i++)
            {
                var vc = valCaps[i];
                if (vc.UsagePage == NativeMethods.HID_USAGE_PAGE_DIGITIZER)
                {
                    ushort usage = vc.IsRange ? vc.UsageMin : vc.Usage;
                    if (usage == NativeMethods.HID_USAGE_DIGITIZER_CONTACT_COUNT)
                    {
                        dev.HasContactCount = true;
                        dev.ContactCountReportId = vc.ReportID;
                        dev.ContactCountLinkCollection = vc.LinkCollection;
                        if (vc.LogicalMax > dev.MaxContacts) dev.MaxContacts = vc.LogicalMax;
                    }
                    else if (usage == NativeMethods.HID_USAGE_DIGITIZER_SCAN_TIME)
                    {
                        dev.HasScanTime = true;
                        dev.ScanTimeLinkCollection = vc.LinkCollection;
                    }
                    else if (usage == NativeMethods.HID_USAGE_DIGITIZER_CONTACT_ID)
                    {
                        getOrAddLink(vc.ReportID, vc.LinkCollection).HasContactId = true;
                    }
                    else if (usage == NativeMethods.HID_USAGE_DIGITIZER_WIDTH)
                    {
                        var cl = getOrAddLink(vc.ReportID, vc.LinkCollection);
                        cl.HasWidth = true;
                        cl.MinWidth = vc.LogicalMin;
                        cl.MaxWidth = vc.LogicalMax;
                        dev.HasWidthHeight = true;
                    }
                    else if (usage == NativeMethods.HID_USAGE_DIGITIZER_HEIGHT)
                    {
                        var cl = getOrAddLink(vc.ReportID, vc.LinkCollection);
                        cl.HasHeight = true;
                        cl.MinHeight = vc.LogicalMin;
                        cl.MaxHeight = vc.LogicalMax;
                        dev.HasWidthHeight = true;
                    }
                }
                else if (vc.UsagePage == NativeMethods.HID_USAGE_PAGE_GENERIC)
                {
                    ushort usage = vc.IsRange ? vc.UsageMin : vc.Usage;
                    if (usage == NativeMethods.HID_USAGE_GENERIC_X)
                    {
                        var cl = getOrAddLink(vc.ReportID, vc.LinkCollection);
                        cl.MinX = vc.LogicalMin;
                        cl.MaxX = vc.LogicalMax;
                        if (vc.LogicalMax > dev.MaxX) dev.MaxX = vc.LogicalMax;
                    }
                    else if (usage == NativeMethods.HID_USAGE_GENERIC_Y)
                    {
                        var cl = getOrAddLink(vc.ReportID, vc.LinkCollection);
                        cl.MinY = vc.LogicalMin;
                        cl.MaxY = vc.LogicalMax;
                        if (vc.LogicalMax > dev.MaxY) dev.MaxY = vc.LogicalMax;
                    }
                }
            }

            foreach (var kv in linkMap)
            {
                if (kv.Value.MaxX <= kv.Value.MinX && kv.Value.MaxY <= kv.Value.MinY) continue;
                List<ContactLinkCaps> list;
                if (!dev.ContactLinksByReportId.TryGetValue(kv.Value.ReportId, out list))
                {
                    list = new List<ContactLinkCaps>();
                    dev.ContactLinksByReportId[kv.Value.ReportId] = list;
                }
                list.Add(kv.Value);
            }

            int slotMax = 0;
            foreach (var list in dev.ContactLinksByReportId.Values)
            {
                list.Sort(delegate(ContactLinkCaps a, ContactLinkCaps b) { return a.LinkCollection.CompareTo(b.LinkCollection); });
                if (list.Count > slotMax) slotMax = list.Count;
            }
            if (slotMax > 0)
            {
                dev.MaxContacts = (dev.MaxContacts <= 0 || dev.MaxContacts > 16) ? slotMax : Math.Min(dev.MaxContacts, slotMax);
            }

            _devices[hDevice] = dev;
            IsAttached = true;
            if (!string.IsNullOrEmpty(dev.DevicePath)) DeviceName = dev.DevicePath;
            MaxContacts = Math.Max(MaxContacts, dev.MaxContacts);
            LogicalMaxX = Math.Max(LogicalMaxX, dev.MaxX);
            LogicalMaxY = Math.Max(LogicalMaxY, dev.MaxY);
            HasConfidenceFlag = HasConfidenceFlag || dev.HasConfidence;
            HasWidthHeight = HasWidthHeight || dev.HasWidthHeight;

            return dev;
        }

        private static string ReadDevicePath(IntPtr hDevice)
        {
            uint charCount = 0;
            NativeMethods.GetRawInputDeviceInfo(hDevice, NativeMethods.RIDI_DEVICENAME, IntPtr.Zero, ref charCount);
            if (charCount == 0) return string.Empty;

            var buf = new byte[charCount * 2];
            uint byteCount = charCount * 2;
            if (NativeMethods.GetRawInputDeviceInfo(hDevice, NativeMethods.RIDI_DEVICENAME, buf, ref byteCount) == unchecked((uint)-1))
            {
                return string.Empty;
            }
            return System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0');
        }

        private void ParseHidReport(CachedHidDevice dev, byte[] report)
        {
            if (report == null || report.Length == 0) return;

            byte reportId = report[0];
            List<ContactLinkCaps> linkCapsList;
            if (!dev.ContactLinksByReportId.TryGetValue(reportId, out linkCapsList))
            {
                // Some descriptors use ReportID 0 (single report without prefix ID)
                if (!dev.ContactLinksByReportId.TryGetValue(0, out linkCapsList))
                {
                    return;
                }
            }

            int contactCount = 0;
            if (dev.HasContactCount)
            {
                uint rawCount;
                if (NativeMethods.HidP_GetUsageValue(
                    NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                    NativeMethods.HID_USAGE_PAGE_DIGITIZER,
                    dev.ContactCountLinkCollection,
                    NativeMethods.HID_USAGE_DIGITIZER_CONTACT_COUNT,
                    out rawCount,
                    dev.PreparsedDataPtr,
                    report,
                    (uint)report.Length) == NativeMethods.HIDP_STATUS_SUCCESS)
                {
                    contactCount = (int)rawCount;
                }
            }

            uint scanTime = 0;
            bool gotScanTime = false;
            if (dev.HasScanTime)
            {
                gotScanTime = NativeMethods.HidP_GetUsageValue(
                    NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                    NativeMethods.HID_USAGE_PAGE_DIGITIZER,
                    dev.ScanTimeLinkCollection,
                    NativeMethods.HID_USAGE_DIGITIZER_SCAN_TIME,
                    out scanTime,
                    dev.PreparsedDataPtr,
                    report,
                    (uint)report.Length) == NativeMethods.HIDP_STATUS_SUCCESS;
            }

            // Hybrid multi-packet check: when contactCount > 0, start a fresh frame
            if (contactCount > 0)
            {
                dev.PendingExpectedCount = contactCount;
                dev.PendingContacts.Clear();
                dev.PendingScanTime = scanTime;
                dev.HasPendingScanTime = gotScanTime;
            }
            else if (dev.HasPendingScanTime && gotScanTime && scanTime != dev.PendingScanTime && dev.PendingContacts.Count > 0)
            {
                // Flush stale incomplete hybrid frame
                EmitFrame(dev.PendingExpectedCount, dev.PendingContacts);
                dev.PendingContacts.Clear();
                dev.PendingExpectedCount = 0;
            }

            var activeContacts = new List<TouchContact>();
            var liftedContacts = new List<TouchContact>();
            var usages = new ushort[16];

            for (int i = 0; i < linkCapsList.Count; i++)
            {
                var lc = linkCapsList[i];
                uint usageLen = (uint)usages.Length;
                bool tipDown = false;
                bool confidence = true;

                if (NativeMethods.HidP_GetUsages(
                    NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                    NativeMethods.HID_USAGE_PAGE_DIGITIZER,
                    lc.LinkCollection,
                    usages,
                    ref usageLen,
                    dev.PreparsedDataPtr,
                    report,
                    (uint)report.Length) == NativeMethods.HIDP_STATUS_SUCCESS)
                {
                    if (lc.HasConfidence) confidence = false;
                    for (uint u = 0; u < usageLen; u++)
                    {
                        if (usages[u] == NativeMethods.HID_USAGE_DIGITIZER_TIP_SWITCH) tipDown = true;
                        if (usages[u] == NativeMethods.HID_USAGE_DIGITIZER_CONFIDENCE) confidence = true;
                    }
                }

                uint contactId = (uint)i;
                if (lc.HasContactId)
                {
                    uint cid;
                    if (NativeMethods.HidP_GetUsageValue(
                        NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                        NativeMethods.HID_USAGE_PAGE_DIGITIZER,
                        lc.LinkCollection,
                        NativeMethods.HID_USAGE_DIGITIZER_CONTACT_ID,
                        out cid,
                        dev.PreparsedDataPtr,
                        report,
                        (uint)report.Length) == NativeMethods.HIDP_STATUS_SUCCESS)
                    {
                        contactId = cid;
                    }
                }

                double normX = ReadNormalizedAxis(dev.PreparsedDataPtr, report, lc.LinkCollection, NativeMethods.HID_USAGE_GENERIC_X, lc.MinX, lc.MaxX);
                double normY = ReadNormalizedAxis(dev.PreparsedDataPtr, report, lc.LinkCollection, NativeMethods.HID_USAGE_GENERIC_Y, lc.MinY, lc.MaxY);

                double normW = 0.0;
                if (lc.HasWidth && lc.MaxWidth > lc.MinWidth)
                {
                    normW = ReadNormalizedDigitizer(dev.PreparsedDataPtr, report, lc.LinkCollection, NativeMethods.HID_USAGE_DIGITIZER_WIDTH, lc.MinWidth, lc.MaxWidth);
                }
                double normH = 0.0;
                if (lc.HasHeight && lc.MaxHeight > lc.MinHeight)
                {
                    normH = ReadNormalizedDigitizer(dev.PreparsedDataPtr, report, lc.LinkCollection, NativeMethods.HID_USAGE_DIGITIZER_HEIGHT, lc.MinHeight, lc.MaxHeight);
                }

                var parsedContact = new TouchContact
                {
                    ContactId = contactId,
                    TipDown = tipDown,
                    Confidence = confidence,
                    X = normX,
                    Y = normY,
                    Width = normW,
                    Height = normH
                };

                if (tipDown)
                {
                    activeContacts.Add(parsedContact);
                }
                else
                {
                    liftedContacts.Add(parsedContact);
                }
            }

            // Prioritize active contacts (TipDown=true) so an idle/lifted slot (e.g. LC=1)
            // never crowds out a still-active contact in a higher slot (e.g. LC=2).
            var packetContacts = new List<TouchContact>(activeContacts.Count + 1);
            packetContacts.AddRange(activeContacts);
            if (activeContacts.Count == 0 && dev.PendingExpectedCount > 0 && liftedContacts.Count > 0)
            {
                packetContacts.Add(liftedContacts[0]);
            }

            if (dev.PendingExpectedCount > 0)
            {
                if (contactCount == 0 && packetContacts.Count == 0)
                {
                    dev.PendingContacts.Clear();
                    dev.PendingExpectedCount = 0;
                    dev.HasPendingScanTime = false;
                    EmitFrame(0, packetContacts);
                    return;
                }

                for (int i = 0; i < packetContacts.Count && dev.PendingContacts.Count < dev.PendingExpectedCount; i++)
                {
                    dev.PendingContacts.Add(packetContacts[i]);
                }

                if (dev.PendingContacts.Count >= dev.PendingExpectedCount || packetContacts.Count == 0)
                {
                    int reportCount = activeContacts.Count > 0 ? Math.Max(dev.PendingExpectedCount, activeContacts.Count) : dev.PendingExpectedCount;
                    if (activeContacts.Count == 0 && dev.PendingContacts.Count > 0 && !dev.PendingContacts[0].TipDown)
                    {
                        reportCount = 0;
                    }
                    EmitFrame(reportCount, dev.PendingContacts);
                    dev.PendingContacts.Clear();
                    dev.PendingExpectedCount = 0;
                    dev.HasPendingScanTime = false;
                }
            }
            else
            {
                // Single-packet or lift-off packet where ContactCount == 0
                EmitFrame(activeContacts.Count, packetContacts);
            }
        }

        private void EmitFrame(int reportedCount, IList<TouchContact> contacts)
        {
            var copy = new List<TouchContact>(contacts.Count);
            for (int i = 0; i < contacts.Count; i++)
            {
                copy.Add(contacts[i]);
            }

            var frame = new TouchFrame
            {
                TimestampMs = NativeMethods.GetMonotonicMs(),
                ReportedContactCount = reportedCount,
                Contacts = copy,
                IsSimulated = false
            };

            var handler = FrameReceived;
            if (handler != null)
            {
                handler(this, frame);
            }
        }

        private static double ReadNormalizedAxis(IntPtr preparsed, byte[] report, ushort lc, ushort usage, int min, int max)
        {
            if (max <= min) return 0.0;
            int value;
            if (min < 0)
            {
                if (NativeMethods.HidP_GetScaledUsageValue(
                    NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                    NativeMethods.HID_USAGE_PAGE_GENERIC,
                    lc,
                    usage,
                    out value,
                    preparsed,
                    report,
                    (uint)report.Length) != NativeMethods.HIDP_STATUS_SUCCESS)
                {
                    return 0.0;
                }
            }
            else
            {
                uint raw;
                if (NativeMethods.HidP_GetUsageValue(
                    NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                    NativeMethods.HID_USAGE_PAGE_GENERIC,
                    lc,
                    usage,
                    out raw,
                    preparsed,
                    report,
                    (uint)report.Length) != NativeMethods.HIDP_STATUS_SUCCESS)
                {
                    return 0.0;
                }
                value = (int)raw;
            }

            double norm = (double)(value - min) / (double)(max - min);
            if (norm < 0.0) return 0.0;
            if (norm > 1.0) return 1.0;
            return norm;
        }

        private static double ReadNormalizedDigitizer(IntPtr preparsed, byte[] report, ushort lc, ushort usage, int min, int max)
        {
            if (max <= min) return 0.0;
            uint raw;
            if (NativeMethods.HidP_GetUsageValue(
                NativeMethods.HIDP_REPORT_TYPE.HidP_Input,
                NativeMethods.HID_USAGE_PAGE_DIGITIZER,
                lc,
                usage,
                out raw,
                preparsed,
                report,
                (uint)report.Length) != NativeMethods.HIDP_STATUS_SUCCESS)
            {
                return 0.0;
            }
            double norm = (double)((int)raw - min) / (double)(max - min);
            if (norm < 0.0) return 0.0;
            if (norm > 1.0) return 1.0;
            return norm;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_registered)
            {
                try
                {
                    var rid = new NativeMethods.RAWINPUTDEVICE[1];
                    rid[0].usUsagePage = NativeMethods.HID_USAGE_PAGE_DIGITIZER;
                    rid[0].usUsage = NativeMethods.HID_USAGE_DIGITIZER_TOUCH_PAD;
                    rid[0].dwFlags = NativeMethods.RIDEV_REMOVE;
                    rid[0].hwndTarget = IntPtr.Zero;
                    NativeMethods.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICE)));
                }
                catch { }
                _registered = false;
            }

            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource.Dispose();
                _hwndSource = null;
            }

            foreach (var d in _devices.Values)
            {
                d.Dispose();
            }
            _devices.Clear();
        }
    }
}
