// WinStats - a tiny system monitor for the Windows 11 taskbar, inspired by Stats for macOS
// (https://github.com/exelban/stats). One tray icon per module, click for a details popup.
// Builds with the C# compiler that ships with Windows (see build.cmd) - no SDK required.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace WinStats
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                         ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int n, uint dpi);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        // The larger icons are a layered window on the taskbar, kept directly above it.
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref Size size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);

        // Power plans (powrprof): active scheme, its processor settings and the Windows 11 power mode overlay.
        [DllImport("powrprof.dll")] public static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] public static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] public static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
        [DllImport("powrprof.dll")] public static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] public static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] public static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] public static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] public static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
        [DllImport("kernel32.dll")] public static extern IntPtr LocalFree(IntPtr p);
        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;   // SystemStatusFlag 1 = energy saver on
            public int BatteryLifeTime, BatteryFullLifeTime;
        }
        [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int n);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint Size, Time; }
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);

        // DXGI, only to learn each graphics adapter's name, memory size and LUID (the id the GPU counters use).
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DXGI_ADAPTER_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
        }
        // The Slot* methods only keep the COM vtable layout; they are never called.
        [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDXGIFactory
        {
            void Slot0(); void Slot1(); void Slot2(); void Slot3();
            [PreserveSig] int EnumAdapters(uint index, out IDXGIAdapter adapter);
        }
        [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDXGIAdapter
        {
            void Slot0(); void Slot1(); void Slot2(); void Slot3(); void Slot4();
            [PreserveSig] int GetDesc(out DXGI_ADAPTER_DESC desc);
        }
        [DllImport("dxgi.dll")] public static extern int CreateDXGIFactory1(ref Guid iid, out IDXGIFactory factory);

        // GPU temperature from the graphics kernel (what Task Manager shows), opened by the adapter's LUID.
        [StructLayout(LayoutKind.Sequential)] public struct D3DKMT_OPENADAPTERFROMLUID { public uint LuidLow; public int LuidHigh; public uint hAdapter; }
        [StructLayout(LayoutKind.Sequential)] public struct D3DKMT_QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pData; public uint Size; }
        [StructLayout(LayoutKind.Sequential)] public struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }
        [DllImport("gdi32.dll")] public static extern int D3DKMTOpenAdapterFromLuid(ref D3DKMT_OPENADAPTERFROMLUID p);
        [DllImport("gdi32.dll")] public static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO p);
        [DllImport("gdi32.dll")] public static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER p);

        // Drive model and temperature via IOCTL_STORAGE_QUERY_PROPERTY; a handle without read/write access is enough.
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr h, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

        // Battery details (rate, voltage, capacities) through the battery class driver.
        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SetupDiGetClassDevs(ref Guid cls, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll")] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid cls, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        // Battery level of Bluetooth devices: the device property Windows' own Bluetooth settings show.
        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        public struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetAllDevices(IntPtr cls, string enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll")] public static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        public static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[] buffer, int size, out int required, int flags);

        // Paired classic Bluetooth devices with their connection state and name.
        [StructLayout(LayoutKind.Sequential)]
        public struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            public int fReturnAuthenticated, fReturnRemembered, fReturnUnknown, fReturnConnected, fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            public int fConnected, fRemembered, fAuthenticated;
            public long stLastSeen1, stLastSeen2, stLastUsed1, stLastUsed2;   // two SYSTEMTIMEs, unused
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        }
        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO info);
        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern bool BluetoothFindNextDevice(IntPtr find, ref BLUETOOTH_DEVICE_INFO info);
        [DllImport("bthprops.cpl")] public static extern bool BluetoothFindDeviceClose(IntPtr find);

        // Optional NVIDIA driver telemetry.
        [DllImport("nvml.dll")] public static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] public static extern int nvmlShutdown();
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetHandleByPciBusId_v2(string bus, out IntPtr device);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint degrees);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [StructLayout(LayoutKind.Sequential)] public struct NvUtilization { public uint Gpu, Memory; }
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvUtilization rates);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);

        // Monitor control over DDC/CI (the same channel the monitor's own vendor tools use).
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }
        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [DllImport("dxva2.dll")] public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
        [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll")] public static extern bool DestroyPhysicalMonitor(IntPtr h);
        [DllImport("dxva2.dll")] public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint current, out uint max);
        [DllImport("dxva2.dll")] public static extern bool SetVCPFeature(IntPtr h, byte code, uint value);
        [DllImport("dxva2.dll")] public static extern bool GetCapabilitiesStringLength(IntPtr h, out uint length);
        [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] public static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder caps, uint length);
    }

    static class U
    {
        public static string Bytes(double b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (b >= 1024 && i < 4) { b /= 1024; i++; }
            return b.ToString(i == 0 || b >= 100 ? "0" : (b >= 10 ? "0.0" : "0.00")) + " " + u[i];
        }

        // At most 4 characters, for the tray icon.
        public static string Short(double b)
        {
            b /= 1024; if (b < 1000) return b.ToString("0") + "K";
            b /= 1024; if (b < 10) return b.ToString("0.0") + "M";
            if (b < 1000) return b.ToString("0") + "M";
            b /= 1024; return b.ToString(b < 10 ? "0.0" : "0") + "G";
        }

        public static string Duration(double seconds)
        {
            TimeSpan t = TimeSpan.FromSeconds(seconds);
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h " + t.Minutes + "m";
            return t.Hours + "h " + t.Minutes + "m";
        }

        public static bool Light(string value)
        {
            try
            {
                object o = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", value, 0);
                return o is int && (int)o != 0;
            }
            catch { return false; }
        }

        public static float Clamp01(float v) { return float.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        public static string Celsius(float c) { return c.ToString("0") + " °C"; }

        // Reject uninitialized sensors and driver sentinels, including NaN and 255 °C.
        public static float Temperature(float c) { return c > 0 && c <= 150 ? c : 0; }

        public static string Pci(int bus, int device, int function)
        {
            return bus.ToString("X2") + ":" + device.ToString("X2") + "." + function.ToString("X");
        }

        public static string Mhz(double mhz) { return mhz >= 1000 ? (mhz / 1000).ToString("0.00") + " GHz" : mhz.ToString("0") + " MHz"; }
    }

    static class Draw
    {
        public static int TrayStrokeWidth(int size)
        {
            return Math.Max(1, (int)Math.Round(size / 16f, MidpointRounding.AwayFromZero));
        }

        public static GraphicsPath RoundedBox(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            GraphicsPath path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Darken the accents on a light taskbar so thin strokes and small type stay visible.
        public static Color TrayAccent(Color accent, Color fg)
        {
            if (fg.GetBrightness() > 0.5f) return accent;
            return Color.FromArgb(accent.R * 2 / 3, accent.G * 2 / 3, accent.B * 2 / 3);
        }

        // Draws text as large as fits into the rectangle, centered.
        public static void Fit(Graphics g, string t, RectangleF r, Color c, bool bold)
        {
            if (string.IsNullOrEmpty(t)) return;
            FontStyle fs = bold ? FontStyle.Bold : FontStyle.Regular;
            float em = r.Height * 1.2f;
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                Font f = new Font("Segoe UI", em, fs, GraphicsUnit.Pixel);
                SizeF m = g.MeasureString(t, f, 10000, sf);
                if (m.Width > r.Width)
                {
                    em = em * r.Width / m.Width;
                    f.Dispose();
                    f = new Font("Segoe UI", em, fs, GraphicsUnit.Pixel);
                    m = g.MeasureString(t, f, 10000, sf);
                }
                using (SolidBrush b = new SolidBrush(c))
                    g.DrawString(t, f, b, r.X + (r.Width - m.Width) / 2, r.Y + (r.Height - m.Height) / 2 - em * 0.06f, sf);
                f.Dispose();
            }
        }

        // Like Fit, with a half-size suffix raised to the top of the digits (a superscript "%").
        public static void FitWithSuperscript(Graphics g, string t, string sup, RectangleF r, Color c, bool bold)
        {
            if (string.IsNullOrEmpty(t)) return;
            FontStyle fs = bold ? FontStyle.Bold : FontStyle.Regular;
            const float ratio = 0.6f;
            float em = r.Height * 1.2f;
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                SizeF m, ms;
                float gap;
                using (Font f = new Font("Segoe UI", em, fs, GraphicsUnit.Pixel))
                using (Font fsup = new Font("Segoe UI", em * ratio, fs, GraphicsUnit.Pixel))
                {
                    m = g.MeasureString(t, f, 10000, sf); ms = g.MeasureString(sup, fsup, 10000, sf);
                }
                gap = em * 0.04f;
                float total = m.Width + gap + ms.Width;
                if (total > r.Width) { float k = r.Width / total; em *= k; m = new SizeF(m.Width * k, m.Height * k); ms = new SizeF(ms.Width * k, ms.Height * k); gap *= k; total = r.Width; }
                float x = r.X + (r.Width - total) / 2, y = r.Y + (r.Height - m.Height) / 2 - em * 0.06f;
                // Segoe UI digits start about 0.37 em below the top of the line; line both tops up.
                float ys = y + 0.37f * (em - em * ratio);
                using (Font f = new Font("Segoe UI", em, fs, GraphicsUnit.Pixel))
                using (Font fsup = new Font("Segoe UI", em * ratio, fs, GraphicsUnit.Pixel))
                using (SolidBrush b = new SolidBrush(c))
                {
                    g.DrawString(t, f, b, x, y, sf);
                    g.DrawString(sup, fsup, b, x + m.Width + gap, ys, sf);
                }
            }
        }

        public static void Chart(Graphics g, RectangleF r, List<float> hist, float max, Color c, int points)
        {
            int n = Math.Min(points, hist.Count);
            if (n < 2) return;
            int start = hist.Count - n;
            if (max <= 0)
            {
                max = 1;
                for (int i = start; i < hist.Count; i++) max = Math.Max(max, hist[i]);
            }
            float step = r.Width / (points - 1);
            PointF[] pts = new PointF[n + 2];
            for (int i = 0; i < n; i++)
            {
                float v = U.Clamp01(hist[start + i] / max);
                pts[i + 1] = new PointF(r.Right - (n - 1 - i) * step, r.Bottom - v * (r.Height - 1) - 0.5f);
            }
            pts[0] = new PointF(pts[1].X, r.Bottom);
            pts[n + 1] = new PointF(r.Right, r.Bottom);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(90, c))) g.FillPolygon(b, pts);
            PointF[] line = new PointF[n];
            Array.Copy(pts, 1, line, 0, n);
            using (Pen p = new Pen(c, Math.Max(1f, r.Height / 24f))) g.DrawLines(p, line);
        }
    }

    // Per-process CPU and memory, only sampled while a popup that shows it is open.
    static class Procs
    {
        static Dictionary<int, TimeSpan> prev = new Dictionary<int, TimeSpan>();
        static HashSet<int> denied = new HashSet<int>();
        public static List<KeyValuePair<string, double>> TopCpu = new List<KeyValuePair<string, double>>();
        public static List<KeyValuePair<string, double>> TopMem = new List<KeyValuePair<string, double>>();

        public static void Sample(double dt)
        {
            Dictionary<string, double> cpu = new Dictionary<string, double>();
            Dictionary<string, double> mem = new Dictionary<string, double>();
            Dictionary<int, TimeSpan> cur = new Dictionary<int, TimeSpan>();
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    int id = p.Id;
                    if (id == 0) continue;
                    string n = p.ProcessName;
                    double v;
                    mem.TryGetValue(n, out v);
                    mem[n] = v + p.WorkingSet64;
                    if (denied.Contains(id)) continue;
                    TimeSpan t;
                    try { t = p.TotalProcessorTime; }
                    catch { denied.Add(id); continue; }
                    cur[id] = t;
                    TimeSpan o;
                    if (dt > 0 && prev.TryGetValue(id, out o))
                    {
                        cpu.TryGetValue(n, out v);
                        cpu[n] = v + (t - o).TotalSeconds / dt / Environment.ProcessorCount * 100;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            prev = cur;
            TopCpu = cpu.OrderByDescending(k => k.Value).Take(5).ToList();
            TopMem = mem.OrderByDescending(k => k.Value).Take(5).ToList();
        }
    }

    // These values are saved in the registry. Append new styles to preserve existing settings.
    enum WidgetStyle
    {
        Mini, BarWithLetter, LineChart, BarWithSymbol, SymbolWithValue, SegmentedMeters, LoadRings, LargeReadings
    }

    abstract class Module
    {
        public string Name, Label;
        public Color Color;
        public List<float> History = new List<float>();
        public float HistoryMax = 100;      // 0 = scale to the largest visible value
        public float Value;                 // 0..1, used by the bar widget
        public string IconText = "", BigText = "", Tooltip = "";
        public string IconUnit = "";        // "%" when IconText is a percentage
        public static bool PercentSign;     // draw IconUnit as a small superscript next to the value
        public float[] Bars;                // optional row of small bars in the popup (CPU cores)
        public bool WantsProcesses;
        public bool Busy;                   // fast adaptive sampling, independent of the icon's selected reading
        public NotifyIcon Tray;
        public IntPtr HIcon;

        // Optional readings offered under "Icon shows" (e.g. CPU load and temperature). Each ticked reading gets
        // its own icon: the module's icon shows the first one (Reading), the others get a ReadingIcon each.
        public string[] Readings;
        public int Reading;
        public int Shown = 1;   // bit i set: reading i has an icon
        public List<ReadingIcon> Extras = new List<ReadingIcon>();

        // Puts reading n onto icon t (this module or one of its extra icons). Called at the end of Update.
        public virtual void Present(Module t, int n) { }

        public bool ShowsExtra(ReadingIcon x) { return ((Shown >> x.Index) & 1) != 0 && x.Index != Reading; }

        // Fills the extra icons after Update has sampled.
        public void PresentExtras()
        {
            foreach (ReadingIcon x in Extras)
            {
                if (!ShowsExtra(x)) continue;
                Present(x, x.Index);
                x.Tooltip = Tooltip;
                x.Busy = Busy;
                x.Label = Label;   // e.g. SSD or HDD, after the drive shown
            }
        }

        // Puts a temperature on the icon; the bar and ring widgets scale it from 0 to 100 °C.
        public void ShowTemperature(float c)
        {
            IconUnit = ""; HistoryMax = 100;
            if (c <= 0) { ShowMissing(); return; }
            Value = U.Clamp01(c / 100f);
            IconText = c.ToString("0") + "°"; BigText = U.Celsius(c);
            Push(c);
        }

        public void ShowMissing() { Value = 0; IconText = "-"; IconUnit = ""; BigText = "n/a"; Push(0); }

        public void ShowPercent(float pct)
        {
            HistoryMax = 100;
            Value = U.Clamp01(pct / 100f);
            IconText = pct.ToString("0"); IconUnit = "%"; BigText = pct.ToString("0") + "%";
            Push(pct);
        }

        // A value without a fixed scale (clock, watts, throughput): the bar widgets show it against the highest seen.
        public void ShowAmount(float v, float peak, string text, string unit, string big)
        {
            HistoryMax = 0;
            Value = peak > 0 ? U.Clamp01(v / peak) : 0;
            IconText = text; IconUnit = unit; BigText = big;
            Push(v);
        }

        public virtual bool Available { get { return true; } }
        // A module that returns a menu here opens it on left-click instead of the details popup.
        public virtual ContextMenuStrip ClickMenu() { return null; }
        public abstract void Update(double dt);
        public abstract void Details(List<string[]> rows);   // { key, value }; value == null => section header
        // Special rows: { Note, text } wrapped dim text; { Hint, text } wrapped text after a pointing-up hand;
        // { Link, label, id } a clickable line that calls Action(id).
        public const string Note = "\u0001note", Hint = "\u0001hint", Link = "\u0001link";
        public virtual void Action(string id) { }

        public void Push(float v)
        {
            History.Add(v);
            if (History.Count > 120) History.RemoveAt(0);
        }

        // Symbol for the bar and value widgets, drawn into the square r.
        protected internal virtual void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            Draw.Fit(g, Label.Substring(0, 1), r, ((SolidBrush)b).Color, true);
        }

        // The symbol helpers map unit-square coordinates into r and snap them to the pixel grid,
        // so strokes cover whole pixels and stay sharp at tray-icon sizes.
        static float Snap(float v, Pen p)
        {
            bool odd = p == null ? false : ((int)Math.Round(p.Width)) % 2 == 1;
            return odd ? (float)Math.Floor(v) + 0.5f : (float)Math.Round(v);
        }

        // p == null: snap to whole pixels (for fills); otherwise to stroke centres.
        protected static RectangleF Box(RectangleF r, Pen p, float x, float y, float w, float h)
        {
            float x1 = Snap(r.X + x * r.Width, p), y1 = Snap(r.Y + y * r.Height, p);
            float x2 = Snap(r.X + (x + w) * r.Width, p), y2 = Snap(r.Y + (y + h) * r.Height, p);
            return new RectangleF(x1, y1, x2 - x1, y2 - y1);
        }

        protected static void Line(Graphics g, Pen p, RectangleF r, float x1, float y1, float x2, float y2)
        {
            g.DrawLine(p, Snap(r.X + x1 * r.Width, p), Snap(r.Y + y1 * r.Height, p), Snap(r.X + x2 * r.Width, p), Snap(r.Y + y2 * r.Height, p));
        }

        protected static void Outline(Graphics g, Pen p, RectangleF r, float x, float y, float w, float h)
        {
            RectangleF o = Box(r, p, x, y, w, h);
            using (GraphicsPath path = Draw.RoundedBox(o, p.Width)) g.DrawPath(p, path);
        }

        protected void DrawValue(Graphics g, RectangleF r, Color fg)
        {
            if (IconUnit.Length > 0 && (PercentSign || IconUnit != "%")) Draw.FitWithSuperscript(g, IconText, IconUnit, r, fg, true);
            else Draw.Fit(g, IconText, r, fg, true);
        }

        protected void PaintSymbol(Graphics g, RectangleF bounds, int size, Color fg)
        {
            using (Pen p = new Pen(fg, Draw.TrayStrokeWidth(size)))
            using (SolidBrush b = new SolidBrush(fg)) DrawSymbol(g, bounds, p, b);
        }

        void DrawSegmentedMeter(Graphics g, int s, Color fg)
        {
            int symbolSize = (int)Math.Round(s * 0.69f);
            PaintSymbol(g, new RectangleF((s - symbolSize) / 2, 0, symbolSize, symbolSize), s, fg);

            const int count = 5;
            int gap = Math.Max(1, s / 16);
            int width = (s - (count - 1) * gap - 2) / count;
            int x = (s - count * width - (count - 1) * gap) / 2;
            int height = Math.Max(2, s / 8);
            int filled = (int)Math.Round(count * U.Clamp01(Value), MidpointRounding.AwayFromZero);
            using (SolidBrush active = new SolidBrush(Draw.TrayAccent(Color, fg)))
            using (SolidBrush rest = new SolidBrush(Color.FromArgb(64, fg)))
                for (int i = 0; i < count; i++)
                    g.FillRectangle(i < filled ? active : rest, x + i * (width + gap), s - height - 1, width, height);
        }

        void DrawLoadRing(Graphics g, int s, Color fg)
        {
            int stroke = Draw.TrayStrokeWidth(s);
            float inset = 1 + stroke / 2f;
            RectangleF ring = new RectangleF(inset, inset, s - 2 * inset, s - 2 * inset);
            float level = U.Clamp01(Value);
            using (Pen track = new Pen(Color.FromArgb(62, fg), stroke)) g.DrawEllipse(track, ring);
            if (level > 0)
            {
                using (Pen active = new Pen(Draw.TrayAccent(Color, fg), stroke))
                {
                    active.StartCap = active.EndCap = LineCap.Round;
                    if (level == 1) g.DrawEllipse(active, ring);
                    else g.DrawArc(active, ring, -90, 360 * level);
                }
            }

            int symbolSize = (int)Math.Round(s * 0.52f);
            int start = (s - symbolSize) / 2;
            PaintSymbol(g, new RectangleF(start, start, symbolSize, symbolSize), s, fg);
        }

        public virtual void DrawIcon(Graphics g, int s, Color fg, WidgetStyle style)
        {
            if (style == WidgetStyle.LineChart)
            {
                float baseline = s - 1.5f;
                Draw.Chart(g, new RectangleF(1, 2, s - 2, baseline - 2), History, HistoryMax,
                    Draw.TrayAccent(Color, fg), Math.Max(8, s / 2));
                using (Pen p = new Pen(Color.FromArgb(85, fg))) g.DrawLine(p, 1, baseline, s - 1, baseline);
            }
            else if (style == WidgetStyle.SymbolWithValue)
            {
                // Symbol on top, value below.
                float a = (float)Math.Round(s * 0.48f);
                PaintSymbol(g, new RectangleF((float)Math.Floor((s - a) / 2), 0, a, a), s, fg);
                float top = a + Math.Max(1, s / 16);
                DrawValue(g, new RectangleF(0, top, s, s - top), fg);
            }
            else if (style == WidgetStyle.BarWithLetter || style == WidgetStyle.BarWithSymbol)
            {
                float w = (float)Math.Round(s * 0.24f);
                float x = s - w - Math.Max(1, s / 16);
                if (style == WidgetStyle.BarWithSymbol)
                {
                    float a = x - Math.Max(1, s / 16);
                    PaintSymbol(g, new RectangleF(0, (float)Math.Floor((s - a) / 2), a, a), s, fg);
                }
                else Draw.Fit(g, Label.Substring(0, 1), new RectangleF(0, 0, x - 1, s), fg, true);

                float inset = Math.Max(1, (float)Math.Round(s / 8f));
                float trackHeight = s - inset * 2, bottom = s - inset;
                using (GraphicsPath track = Draw.RoundedBox(new RectangleF(x, inset, w, trackHeight), w / 2))
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(65, fg))) g.FillPath(b, track);
                    float fillHeight = trackHeight * U.Clamp01(Value);
                    if (fillHeight > 0)
                    {
                        fillHeight = Math.Max(1, (float)Math.Round(fillHeight));
                        GraphicsState state = g.Save();
                        g.SetClip(new RectangleF(x, bottom - fillHeight, w, fillHeight), CombineMode.Intersect);
                        using (SolidBrush b = new SolidBrush(Draw.TrayAccent(Color, fg))) g.FillPath(b, track);
                        g.Restore(state);
                    }
                }
            }
            else if (style == WidgetStyle.SegmentedMeters) DrawSegmentedMeter(g, s, fg);
            else if (style == WidgetStyle.LoadRings) DrawLoadRing(g, s, fg);
            else if (style == WidgetStyle.LargeReadings)
            {
                DrawValue(g, new RectangleF(0, 0, s, s * 0.68f), fg);
                Draw.Fit(g, Label, new RectangleF(1, s * 0.69f, s - 2, s * 0.3f), Draw.TrayAccent(Color, fg), true);
            }
            else
            {
                Draw.Fit(g, Label, new RectangleF(1, 0, s - 2, s * 0.39f), Color.FromArgb(185, fg), true);
                DrawValue(g, new RectangleF(1, s * 0.4f, s - 2, s * 0.6f), fg);
            }
        }
    }

    // An extra tray icon for one more reading of a module (e.g. a second CPU icon for the temperature).
    // The module samples; this only holds what the icon shows. Clicks open the module's popup.
    class ReadingIcon : Module
    {
        public readonly Module Owner;
        public readonly int Index;

        public ReadingIcon(Module owner, int index)
        {
            Owner = owner; Index = index;
            Name = owner.Name; Label = owner.Label; Color = owner.Color;
            WantsProcesses = owner.WantsProcesses; Bars = owner.Bars;
        }

        public override ContextMenuStrip ClickMenu() { return Owner.ClickMenu(); }
        public override void Update(double dt) { }
        public override void Details(List<string[]> rows) { Owner.Details(rows); }
        public override void Action(string id) { Owner.Action(id); }
        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b) { Owner.DrawSymbol(g, r, p, b); }
    }

    // Snapshot of the active power plan's processor settings and the power mode, plus hints when
    // a setting works against the user (e.g. a raised minimum processor state that keeps the CPU hot).
    class PowerInfo
    {
        static Guid SubProcessor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        static Guid ProcMin = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c");
        static Guid ProcMax = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
        public const int HighMin = 50;   // a minimum processor state from here on keeps the CPU from slowing down

        public Guid Scheme;
        public string Plan = "";
        public string ModeAc, ModeDc;    // null if unknown
        public bool OnAc = true, HasBattery;
        public int MinAc = -1, MinDc = -1, MaxAc = -1, MaxDc = -1;
        public int SaverAt = -1;         // battery level at which energy saver turns on: 0 = never, 100 = always
        public bool SaverOn;
        static Guid SubEnergySaver = new Guid("de830923-a562-41af-a086-e3a2c6bad2da");
        static Guid SaverThreshold = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");

        public string SaverText
        {
            get
            {
                if (SaverOn) return "On";
                if (SaverAt == 0) return "Never turns on";
                if (SaverAt >= 100) return "Always on";
                return SaverAt > 0 ? "Turns on at " + SaverAt + "%" : null;
            }
        }

        public int Min { get { return OnAc ? MinAc : MinDc; } }
        public int Max { get { return OnAc ? MaxAc : MaxDc; } }
        public string Mode { get { return OnAc ? ModeAc : ModeDc; } }

        public static PowerInfo Read()
        {
            PowerInfo p = new PowerInfo();
            PowerStatus ps = SystemInformation.PowerStatus;
            p.OnAc = ps.PowerLineStatus != PowerLineStatus.Offline;
            p.HasBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && ps.BatteryChargeStatus != BatteryChargeStatus.Unknown;
            IntPtr sp;
            if (Native.PowerGetActiveScheme(IntPtr.Zero, out sp) != 0) return null;
            p.Scheme = (Guid)Marshal.PtrToStructure(sp, typeof(Guid));
            Native.LocalFree(sp);
            p.Plan = PlanName(p.Scheme);
            uint v;
            if (Native.PowerReadACValueIndex(IntPtr.Zero, ref p.Scheme, ref SubProcessor, ref ProcMin, out v) == 0) p.MinAc = (int)v;
            if (Native.PowerReadDCValueIndex(IntPtr.Zero, ref p.Scheme, ref SubProcessor, ref ProcMin, out v) == 0) p.MinDc = (int)v;
            if (Native.PowerReadACValueIndex(IntPtr.Zero, ref p.Scheme, ref SubProcessor, ref ProcMax, out v) == 0) p.MaxAc = (int)v;
            if (Native.PowerReadDCValueIndex(IntPtr.Zero, ref p.Scheme, ref SubProcessor, ref ProcMax, out v) == 0) p.MaxDc = (int)v;
            if (Native.PowerReadDCValueIndex(IntPtr.Zero, ref p.Scheme, ref SubEnergySaver, ref SaverThreshold, out v) == 0) p.SaverAt = (int)v;
            Native.SYSTEM_POWER_STATUS st;
            if (Native.GetSystemPowerStatus(out st)) p.SaverOn = (st.SystemStatusFlag & 1) != 0;
            // The power mode chosen in Settings is stored per power source; fall back to the effective one.
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes"))
                {
                    if (k != null)
                    {
                        object ac = k.GetValue("ActiveOverlayAcPowerScheme"), dc = k.GetValue("ActiveOverlayDcPowerScheme");
                        if (ac != null) p.ModeAc = ModeName(new Guid(ac.ToString()));
                        if (dc != null) p.ModeDc = ModeName(new Guid(dc.ToString()));
                    }
                }
            }
            catch { }
            if (p.Mode == null)
            {
                try
                {
                    Guid o;
                    if (Native.PowerGetEffectiveOverlayScheme(out o) == 0)
                    {
                        if (p.OnAc) p.ModeAc = ModeName(o); else p.ModeDc = ModeName(o);
                    }
                }
                catch { }
            }
            return p;
        }

        static string PlanName(Guid g)
        {
            switch (g.ToString())
            {
                case "381b4222-f694-41f0-9685-ff5bb260df2e": return "Balanced";
                case "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c": return "High performance";
                case "a1841308-3541-4fab-bc81-f71556f20b4a": return "Power saver";
                case "e9a42b02-d5df-448d-aa00-03f14749eb61": return "Ultimate performance";
            }
            try
            {
                uint size = 0;
                Native.PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref size);
                byte[] buf = new byte[size];
                if (size > 0 && Native.PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) == 0)
                    return Encoding.Unicode.GetString(buf).TrimEnd('\0');
            }
            catch { }
            return "Custom";
        }

        static string ModeName(Guid g)
        {
            switch (g.ToString())
            {
                case "961cc777-2547-4f9d-8174-7d86181b8a7a": return "Best power efficiency";
                case "00000000-0000-0000-0000-000000000000": return "Balanced";
                case "3af9b8d9-7c97-431d-ad78-34a8bfea439f": return "Better performance";
                case "ded574b5-45a0-4f42-8737-46345c09c238": return "Best performance";
            }
            return null;
        }

        public static string ModeNote(string mode)
        {
            switch (mode)
            {
                case "Best power efficiency": return "Lower clocks and less boost: the coolest and quietest mode with the longest battery life, but slower under load.";
                case "Balanced": return "Boosts under load and slows down when idle. A good default for most work.";
                case "Better performance": return "Boosts sooner than Balanced, still slows down when idle.";
                case "Best performance": return "Boosts highest and soonest: fastest, but warmest and loudest, and the battery drains fastest.";
            }
            return null;
        }

        // Hints for settings that work against the user, each with an optional fix { text, link label, action id }.
        public List<string[]> Hints(float cpuTemp)
        {
            List<string[]> h = new List<string[]>();
            // High and Ultimate performance keep the minimum at 100% by design; only flag it in other plans.
            bool fullSpeedPlan = Plan == "High performance" || Plan == "Ultimate performance";
            if (MinAc >= HighMin && !fullSpeedPlan)
                h.Add(new[] { "Minimum processor state is " + MinAc + "% when plugged in. The CPU cannot slow down when idle, so it stays hot and the fans keep spinning. Windows' default in the Balanced plan is 5%; laptop control apps sometimes raise it.", "Set to 5% when plugged in", "minac" });
            if (HasBattery && MinDc >= HighMin && !fullSpeedPlan)
                h.Add(new[] { "Minimum processor state is " + MinDc + "% on battery. The CPU cannot slow down when idle, which drains the battery. Windows' default in the Balanced plan is 5%.", "Set to 5% on battery", "mindc" });
            if (Max >= 0 && Max < 100)
                h.Add(new[] { "Maximum processor state is " + Max + "%" + (OnAc ? "" : " on battery") + ". This caps the clock speed: cooler and quieter, but noticeably slower.", "Set to 100%", OnAc ? "maxac" : "maxdc" });
            if (!OnAc && Mode == "Best performance")
                h.Add(new[] { "Best performance on battery drains it fastest. Balanced or Best power efficiency lasts much longer.", "Open power settings", "settings" });
            if (OnAc && Mode == "Best performance" && cpuTemp >= 90)
                h.Add(new[] { "The CPU is at " + cpuTemp.ToString("0") + " °C. Balanced runs cooler and quieter at slightly lower peak speed; the laptop's own control app may offer a quiet profile too.", "Open power settings", "settings" });
            return h;
        }

        // Battery popup: energy saver and the power mode on battery.
        public List<string[]> BatteryHints()
        {
            List<string[]> h = new List<string[]>();
            if (SaverAt == 0)
                h.Add(new[] { "Energy saver never turns on by itself, so a low battery runs at full speed until it is empty. Windows' default is to turn it on at 20% or 30%.", "Open energy saver settings", "saversettings" });
            if (!OnAc && ModeDc == "Best performance")
                h.Add(new[] { "Best performance on battery drains it fastest. Balanced or Best power efficiency lasts much longer.", "Open power settings", "settings" });
            return h;
        }

        public void Apply(string id)
        {
            if (id == "settings") { try { Process.Start("ms-settings:powersleep"); } catch { } return; }
            if (id == "saversettings") { try { Process.Start("ms-settings:batterysaver"); } catch { } return; }
            Guid s = Scheme;
            uint r = 1;
            if (id == "minac") r = Native.PowerWriteACValueIndex(IntPtr.Zero, ref s, ref SubProcessor, ref ProcMin, 5);
            if (id == "mindc") r = Native.PowerWriteDCValueIndex(IntPtr.Zero, ref s, ref SubProcessor, ref ProcMin, 5);
            if (id == "maxac") r = Native.PowerWriteACValueIndex(IntPtr.Zero, ref s, ref SubProcessor, ref ProcMax, 100);
            if (id == "maxdc") r = Native.PowerWriteDCValueIndex(IntPtr.Zero, ref s, ref SubProcessor, ref ProcMax, 100);
            if (r == 0) Native.PowerSetActiveScheme(IntPtr.Zero, ref s);   // re-apply so the change takes effect now
            else MessageBox.Show("Windows refused to change the setting (error " + r + ").", "WinStats", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // Read-only AMD Display Library telemetry. One physical adapter can have several display entries.
    // The CPU and GPU modules share a PMLog sample on APUs. Both run under App.Sync.
    class AmdSensors
    {
        delegate IntPtr Allocate(int size);
        static readonly Allocate alloc = n => Marshal.AllocHGlobal(n);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Create(Allocate allocate, int connected, out IntPtr context);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Destroy(IntPtr context);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, [Out] byte[] info, int bytes);
        [DllImport("atiadlxx.dll")] static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int index, [In, Out] int[] data);
        [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive5_Temperature_Get(IntPtr context, int index, int controller, [In, Out] int[] temperature);

        static IntPtr context;
        static readonly Dictionary<string, AmdSensors> devices = new Dictionary<string, AmdSensors>();
        int index;
        // ADLPMLogDataOutput: byte size, then 256 pairs of (supported, value).
        int[] data = new int[1 + 256 * 2];
        long sampled = -1000;
        bool noPmLog;

        public static void Close()
        {
            devices.Clear();
            if (context != IntPtr.Zero)
            {
                try { ADL2_Main_Control_Destroy(context); } catch { }
                context = IntPtr.Zero;
            }
        }

        public static void Open()
        {
            try
            {
                int count;
                if (ADL2_Main_Control_Create(alloc, 1, out context) != 0 ||
                    ADL2_Adapter_NumberOfAdapters_Get(context, out count) != 0 || count < 1 || count > 256) return;
                // Windows AdapterInfo layout (six 256-byte strings and nine ints).
                const int stride = 1572;
                byte[] info = new byte[count * stride];
                if (ADL2_Adapter_AdapterInfo_Get(context, info, info.Length) != 0) return;
                for (int i = 0; i < info.Length; i += stride)
                {
                    if (BitConverter.ToInt32(info, i + 276) != 1002) continue;  // ADL reports decimal 1002
                    string pci = U.Pci(BitConverter.ToInt32(info, i + 264), BitConverter.ToInt32(info, i + 268), BitConverter.ToInt32(info, i + 272));
                    if (!devices.ContainsKey(pci)) devices[pci] = new AmdSensors { index = BitConverter.ToInt32(info, i + 4) };
                }
            }
            catch { Close(); }   // driver not installed or incompatible ADL version
        }

        public static AmdSensors Find(string pci)
        {
            AmdSensors s;
            return pci != null && devices.TryGetValue(pci, out s) ? s : null;
        }

        public int Read(int sensor)
        {
            if (noPmLog) return -1;
            if ((long)Native.GetTickCount64() - sampled >= 250)
            {
                Array.Clear(data, 0, data.Length);
                data[0] = data.Length * 4;
                try
                {
                    if (ADL2_New_QueryPMLogData_Get(context, index, data) != 0) data[0] = 0;
                }
                catch { noPmLog = true; return -1; }
                sampled = (long)Native.GetTickCount64();
            }
            return data[0] != 0 && data[1 + 2 * sensor] == 1 ? data[2 + 2 * sensor] : -1;
        }

        public static float CpuTemperature()
        {
            float t = 0;
            // Avoid polling a discrete GPU just for CPU monitoring when the GPU module is disabled.
            foreach (AmdSensors s in devices.Values)
                if (s.sampled < 0 || s.data[1 + 2 * 32] == 1 || (long)Native.GetTickCount64() - s.sampled > 60000)
                    t = Math.Max(t, U.Temperature(s.Read(32))); // PMLOG_TEMPERATURE_CPU
            return t;
        }

        public float GpuTemperature()
        {
            float t = U.Temperature(Read(8));    // edge
            if (t <= 0) t = U.Temperature(Read(28)); // graphics
            if (t > 0) return t;
            // Older Radeon drivers predate PMLog. ADLTemperature holds size and millidegrees.
            int[] legacy = { 8, 0 };
            try { if (ADL2_Overdrive5_Temperature_Get(context, index, 0, legacy) == 0) return U.Temperature(legacy[1] / 1000f); } catch { }
            return 0;
        }
    }

    class CpuModule : Module
    {
        PowerInfo power;
        DateTime powerRead = DateTime.MinValue;
        PerformanceCounter total;
        PerformanceCounter[] cores;
        PerformanceCounterCategory zones = new PerformanceCounterCategory("Thermal Zone Information");
        long lastIdle, lastTotal;
        volatile bool querying;
        long wmiAt = -60000;
        float wmiTemp;
        string tempSource;
        float temp = -1;
        int loadPct;
        PerformanceCounter perf, baseFreq;   // clock speed = base frequency x "% Processor Performance", as in Task Manager
        float mhz, baseMhz, peakMhz, peakWatts;
        PerformanceCounter[] packages = new PerformanceCounter[0];   // CPU package power in mW, where Windows offers it
        float watts;

        public CpuModule()
        {
            Name = "CPU"; Label = "CPU"; Color = Color.FromArgb(76, 154, 255); WantsProcesses = true;
            try
            {
                // "% Processor Time": the share of time the cores were busy, which Task Manager shows since the
                // 2025 Windows 11 updates. The older "% Processor Utility" also scales by clock speed and reads up
                // to twice as high on CPUs that boost far above their base clock.
                PerformanceCounterCategory cat = new PerformanceCounterCategory("Processor Information");
                string[] names = cat.GetInstanceNames().Where(x => !x.Contains("_Total"))
                    .OrderBy(x => int.Parse(x.Split(',')[0])).ThenBy(x => int.Parse(x.Split(',')[1])).ToArray();
                total = new PerformanceCounter("Processor Information", "% Processor Time", "_Total");
                total.NextValue();
                cores = names.Select(x => new PerformanceCounter("Processor Information", "% Processor Time", x)).ToArray();
            }
            catch
            {
                try
                {
                    total = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                    total.NextValue();
                    cores = Enumerable.Range(0, Environment.ProcessorCount)
                        .Select(i => new PerformanceCounter("Processor", "% Processor Time", i.ToString())).ToArray();
                }
                catch { total = null; cores = new PerformanceCounter[0]; }
            }
            if (cores.Length > 0) Bars = new float[cores.Length];
            try
            {
                baseFreq = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total");
            }
            catch { }
            try
            {
                perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                perf.NextValue();
            }
            catch { perf = null; }
            try
            {
                PerformanceCounterCategory em = new PerformanceCounterCategory("Energy Meter");
                packages = em.GetInstanceNames().Where(x => Regex.IsMatch(x, @"^RAPL_Package\d+_PKG$"))
                    .Select(x => new PerformanceCounter("Energy Meter", "Power", x)).ToArray();
                foreach (PerformanceCounter p in packages) p.NextValue();
            }
            catch { packages = new PerformanceCounter[0]; }
            List<string> readings = new List<string> { "Load", "Temperature" };
            if (perf != null && baseFreq != null) readings.Add("Speed");
            if (packages.Length > 0) readings.Add("Package power");
            Readings = readings.ToArray();
        }

        float Load()
        {
            if (total != null)
                try { return U.Clamp01(total.NextValue() / 100f); } catch { }
            // Some Windows installations lack both sets of processor counters.
            long idle, kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) return 0;
            long elapsed = kernel + user - lastTotal; // kernel includes idle time
            float busy = lastTotal == 0 || elapsed <= 0 ? 0 : 1 - (idle - lastIdle) / (float)elapsed;
            lastIdle = idle;
            lastTotal = kernel + user;
            return U.Clamp01(busy);
        }

        // WMI can be slow or access denied. Keep it off the tray and sampling threads,
        // allow only one query at a time and expire even the last successful sample.
        float WmiTemperature()
        {
            if (querying) return 0;
            long now = (long)Native.GetTickCount64();
            long age = now - wmiAt;
            float previous = wmiTemp;
            if (age >= (previous > 0 ? 5000 : 60000))
            {
                querying = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    float hottest = 0;
                    try
                    {
                        using (ManagementObjectSearcher q = new ManagementObjectSearcher(@"root\WMI",
                            "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature WHERE Active = TRUE"))
                        using (ManagementObjectCollection results = q.Get())
                            foreach (ManagementObject zone in results)
                                using (zone) hottest = Math.Max(hottest, U.Temperature(Convert.ToSingle(zone["CurrentTemperature"]) / 10 - 273.15f));
                    }
                    catch { }
                    wmiTemp = hottest;
                    wmiAt = now;
                    querying = false;
                });
            }
            return age < 10000 ? previous : 0;
        }

        void ReadTemperature()
        {
            float acpi = 0, precise = 0;
            try
            {
                // Re-enumerate with the sample so late and changing zones are included.
                InstanceDataCollectionCollection data = zones.ReadCategory();
                if (data.Contains("Temperature"))
                    foreach (InstanceData z in data["Temperature"].Values)
                        acpi = Math.Max(acpi, U.Temperature(z.RawValue - 273.15f));
                if (data.Contains("High Precision Temperature"))
                    foreach (InstanceData z in data["High Precision Temperature"].Values)
                        precise = Math.Max(precise, U.Temperature(z.RawValue / 10f - 273.15f));
            }
            catch { }
            // Keep cooler control on its original live ACPI counter, never a cached or driver sample.
            if (acpi > 0) { Oasis.Temp = acpi; Oasis.TempAt = DateTime.UtcNow; }
            temp = AmdSensors.CpuTemperature();
            tempSource = "AMD";
            if (temp > 0) return;
            // Some firmware only supplies the precise counter for a subset of zones.
            temp = precise > 0 && precise >= acpi - 1 ? precise : acpi;
            tempSource = "ACPI";
            if (temp > 0) return;
            temp = WmiTemperature();
            tempSource = "ACPI/WMI";
        }

        public override void Update(double dt)
        {
            Value = Load();
            loadPct = (int)Math.Round(Value * 100);
            for (int i = 0; i < cores.Length; i++)
            {
                try { Bars[i] = U.Clamp01(cores[i].NextValue() / 100f); } catch { Bars[i] = 0; }
            }
            ReadTemperature();
            Busy = loadPct >= 30 || temp >= 80;
            mhz = baseMhz = 0;
            if (baseFreq != null) try { baseMhz = baseFreq.NextValue(); } catch { }
            if (perf != null) try { mhz = baseMhz * perf.NextValue() / 100f; } catch { }
            watts = 0;
            foreach (PerformanceCounter p in packages)
            {
                try { watts += p.NextValue() / 1000f; } catch { }
            }
            if ((DateTime.UtcNow - powerRead).TotalSeconds >= 10)
            {
                powerRead = DateTime.UtcNow;
                try { power = PowerInfo.Read(); } catch { power = null; }
            }
            int pct = loadPct;
            Tooltip = "CPU " + pct + "%" + (mhz > 0 ? ", " + U.Mhz(mhz) : "") + (watts > 0 ? ", " + watts.ToString("0") + " W" : "") + (temp > 0 ? ", " + U.Celsius(temp) : "")
                + (power != null && power.Hints(temp).Count > 0 ? "\n☝ Power hint: click for details" : "");
            peakMhz = Math.Max(peakMhz, mhz);
            peakWatts = Math.Max(peakWatts, watts);
            Present(this, Reading);
        }

        public override void Present(Module t, int n)
        {
            switch (Readings[n])
            {
                case "Temperature": t.ShowTemperature(temp); break;
                case "Speed":
                    if (mhz <= 0) { t.ShowMissing(); break; }
                    t.ShowAmount(mhz / 1000f, peakMhz / 1000f, (mhz / 1000f).ToString("0.0"), "G", U.Mhz(mhz));
                    break;
                case "Package power":
                    if (watts <= 0) { t.ShowMissing(); break; }
                    t.ShowAmount(watts, peakWatts, watts.ToString("0"), "W", watts.ToString("0.0") + " W");
                    break;
                default: t.ShowPercent(loadPct); break;
            }
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            // Chip with pins.
            Outline(g, p, r, 0.22f, 0.22f, 0.56f, 0.56f);
            g.FillRectangle(b, Box(r, null, 0.38f, 0.38f, 0.24f, 0.24f));
            foreach (float t in new[] { 0.36f, 0.64f })
            {
                Line(g, p, r, t, 0.05f, t, 0.22f); Line(g, p, r, t, 0.78f, t, 0.95f);
                Line(g, p, r, 0.05f, t, 0.22f, t); Line(g, p, r, 0.78f, t, 0.95f, t);
            }
        }

        public override void Details(List<string[]> rows)
        {
            rows.Add(new[] { "Usage", loadPct + "%" });
            if (mhz > 0) rows.Add(new[] { "Speed", U.Mhz(mhz) + (baseMhz > 0 ? " (base " + U.Mhz(baseMhz) + ")" : "") });
            else if (baseMhz > 0) rows.Add(new[] { "Base speed", U.Mhz(baseMhz) });
            rows.Add(new[] { "Logical cores", Environment.ProcessorCount.ToString() });
            if (watts > 0) rows.Add(new[] { "Package power", watts.ToString("0.0") + " W" });
            if (temp > 0) rows.Add(new[] { "Temperature (" + tempSource + ")", U.Celsius(temp) });
            else rows.Add(new[] { "Temperature", "n/a" });
            rows.Add(new[] { "Uptime", U.Duration(Native.GetTickCount64() / 1000.0) });
            Oasis cooler = App.Cooler;
            if (cooler != null && cooler.Mode > 0)
            {
                rows.Add(new[] { "Oasis cooler", null });
                rows.Add(new[] { "Mode", Oasis.Modes[cooler.Mode] });
                if (cooler.Connected) rows.Add(new[] { "Set to", "Fan " + cooler.Fan + "%, pump " + cooler.Pump + "%" });
                else rows.Add(new[] { Hint, cooler.State + ". The cooler slows down or stops without a connection." });
            }
            PowerInfo pw = power;
            if (pw != null)
            {
                rows.Add(new[] { "Power", null });
                rows.Add(new[] { "Power plan", pw.Plan });
                if (pw.ModeAc != null) rows.Add(new[] { "Plugged in" + (pw.OnAc ? " (now)" : ""), pw.ModeAc });
                if (pw.HasBattery && pw.ModeDc != null) rows.Add(new[] { "On battery" + (pw.OnAc ? "" : " (now)"), pw.ModeDc });
                if (pw.Min >= 0 && pw.Max >= 0) rows.Add(new[] { "Processor state", pw.Min + "% to " + pw.Max + "%" });
                string note = PowerInfo.ModeNote(pw.Mode);
                if (note != null) rows.Add(new[] { Note, note });
                foreach (string[] h in pw.Hints(temp))
                {
                    rows.Add(new[] { Hint, h[0] });
                    rows.Add(new[] { Link, h[1], h[2] });
                }
            }
            rows.Add(new[] { "Top processes", null });
            foreach (KeyValuePair<string, double> p in Procs.TopCpu) rows.Add(new[] { p.Key, p.Value.ToString("0.0") + "%" });
        }

        public override void Action(string id)
        {
            PowerInfo pw = power;
            if (pw == null) return;
            pw.Apply(id);
            try { power = PowerInfo.Read(); powerRead = DateTime.UtcNow; } catch { }
        }
    }

    // Per-app graphics preference (Settings → Display → Graphics), stored as "GpuPreference=n;" per exe path:
    // 0 = let Windows decide, 1 = power saving, 2 = high performance. On a laptop with two GPUs an everyday app
    // forced to high performance keeps the discrete GPU awake whenever it runs.
    static class GpuPrefs
    {
        const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";
        static readonly Dictionary<string, string> Everyday = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "chrome", "Chrome" }, { "msedge", "Edge" }, { "firefox", "Firefox" }, { "brave", "Brave" }, { "opera", "Opera" },
            { "vivaldi", "Vivaldi" }, { "arc", "Arc" }, { "teams", "Teams" }, { "ms-teams", "Teams" }, { "discord", "Discord" },
            { "slack", "Slack" }, { "zoom", "Zoom" }, { "whatsapp", "WhatsApp" }, { "telegram", "Telegram" }, { "spotify", "Spotify" },
            { "code", "VS Code" }, { "outlook", "Outlook" }, { "olk", "Outlook" }, { "explorer", "Explorer" }, { "acrobat", "Acrobat" }
        };

        // Exe paths set to high performance.
        public static List<string> HighPerformance()
        {
            List<string> list = new List<string>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (k == null) return list;
                    foreach (string name in k.GetValueNames())
                    {
                        object v = k.GetValue(name);
                        if (v != null && Regex.IsMatch(v.ToString(), @"(^|;)GpuPreference=2;")) list.Add(name);
                    }
                }
            }
            catch { }
            return list;
        }

        // Everyday apps among them, with a display name.
        public static List<KeyValuePair<string, string>> EverydayOnHighPerformance()
        {
            List<KeyValuePair<string, string>> r = new List<KeyValuePair<string, string>>();
            foreach (string path in HighPerformance())
            {
                string n;
                if (Everyday.TryGetValue(Path.GetFileNameWithoutExtension(path), out n)) r.Add(new KeyValuePair<string, string>(path, n));
            }
            return r;
        }

        public static string Names(List<KeyValuePair<string, string>> apps)
        {
            List<string> n = apps.Select(a => a.Value).Distinct().ToList();
            if (n.Count == 1) return n[0];
            return string.Join(", ", n.Take(n.Count - 1).ToArray()) + " and " + n[n.Count - 1];
        }

        public static string Hint(List<KeyValuePair<string, string>> apps)
        {
            return Names(apps) + (apps.Select(a => a.Value).Distinct().Count() == 1 ? " is" : " are")
                + " set to always use the high-performance GPU. It cannot sleep while "
                + (apps.Count == 1 ? "it is" : "they are") + " open, which drains the battery and adds heat; "
                + "these apps run fine on the integrated GPU. The change applies when the app restarts.";
        }

        // Sets the everyday apps back to "Let Windows decide", keeping any other options in the value.
        public static void Reset()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key, true))
                {
                    if (k == null) return;
                    foreach (KeyValuePair<string, string> a in EverydayOnHighPerformance())
                    {
                        string v = k.GetValue(a.Key).ToString();
                        k.SetValue(a.Key, Regex.Replace(v, @"(^|;)GpuPreference=2;", "$1GpuPreference=0;"));
                    }
                }
            }
            catch { }
        }
    }

    class GpuModule : Module
    {
        PerformanceCounterCategory eng, mem;
        Dictionary<string, CounterSample> prev = new Dictionary<string, CounterSample>();
        SortedDictionary<string, float> util = new SortedDictionary<string, float>();
        SortedDictionary<string, long> used = new SortedDictionary<string, long>();
        Dictionary<string, long> shared = new Dictionary<string, long>();
        Dictionary<string, Perf> perf = new Dictionary<string, Perf>();
        class Adapter
        {
            public string Luid, Name;
            public uint Vendor;
            public string Pci;
            public IntPtr Nvidia;
            public IntelSensors Intel;
            public long Vram;
            public bool Software;   // Microsoft Basic Render Driver: not a real GPU
        }

        List<Adapter> adapters = new List<Adapter>();
        DateTime adaptersRead;
        Adapter shown;

        // Per-app graphics preferences, read every 10 s; only a concern with an integrated and a discrete GPU.
        public static bool Hybrid;
        DateTime prefsRead = DateTime.MinValue;
        int highPerf;
        List<KeyValuePair<string, string>> everyday = new List<KeyValuePair<string, string>>();
        public List<KeyValuePair<string, string>> EverydayOnHighPerformance { get { return Hybrid ? everyday : new List<KeyValuePair<string, string>>(); } }

        // Name of the adapter the tray icon follows; empty = whichever is busiest.
        // Stored by name because Windows hands out new LUIDs on every boot.
        public string Selected = "";

        // What the icons show: the chosen GPU, or the highest value over all GPUs.
        float iconLoad = -1, iconTemp, iconWatts, peakWatts, iconMem = -1;
        double iconClock, peakClock;

        public GpuModule()
        {
            Name = "GPU"; Label = "GPU"; Color = Color.FromArgb(176, 124, 255);
            Readings = new[] { "Load", "Temperature", "Clock", "Power", "Memory used" };
            try { if (PerformanceCounterCategory.Exists("GPU Engine")) eng = new PerformanceCounterCategory("GPU Engine"); } catch { }
            try { if (PerformanceCounterCategory.Exists("GPU Adapter Memory")) mem = new PerformanceCounterCategory("GPU Adapter Memory"); } catch { }
            ReadAdapters();
        }

        public override bool Available { get { return eng != null || adapters.Any(a => !a.Software); } }
        bool nvml;
        IntPtr intelApi;

        public void CloseDrivers()
        {
            AmdSensors.Close();
            if (intelApi != IntPtr.Zero)
            {
                foreach (Adapter a in adapters) a.Intel = null;
                IntelSensors.Close(intelApi);
            }
            intelApi = IntPtr.Zero;
            if (nvml) try { Native.nvmlShutdown(); } catch { }
            nvml = false;
        }

        class Perf
        {
            public float Temp, Hotspot, MemoryTemp; // °C
            public string Source = "WDDM";
            public int Load = -1;
            public double Clock, MemClock;   // MHz
            public int FanRpm;
            public float Watts, WattsLimit;
            public int FanPercent = -1;
            public string PowerLabel = "Power";
        }

        // Intel Graphics Control Library (IGCL). Only the x64 driver exposes telemetry.
        // Match by Windows LUID rather than assuming Intel and DXGI enumerate in the same order.
        class IntelSensors
        {
            const string Library = "ControlLib.dll";
            [StructLayout(LayoutKind.Explicit, Size = 36)]
            struct Init
            {
                [FieldOffset(0)] public int Size;
                [FieldOffset(8)] public int AppVersion;
                [FieldOffset(12)] public int Flags;
            }
            [StructLayout(LayoutKind.Explicit, Size = 320)]
            struct Properties
            {
                [FieldOffset(0)] public int Size;
                [FieldOffset(8)] public IntPtr Id;
                [FieldOffset(16)] public int IdSize;
                [FieldOffset(20)] public int Type;
                [FieldOffset(64)] public int Vendor;
            }
            [StructLayout(LayoutKind.Explicit, Size = 24)]
            struct SensorInfo
            {
                [FieldOffset(0)] public int Size;
                [FieldOffset(8)] public int Type;
            }
            [DllImport(Library)] static extern int ctlInit(ref Init args, out IntPtr api);
            [DllImport(Library)] static extern int ctlClose(IntPtr api);
            [DllImport(Library)] static extern int ctlEnumerateDevices(IntPtr api, ref uint count, [Out] IntPtr[] devices);
            [DllImport(Library)] static extern int ctlGetDeviceProperties(IntPtr device, ref Properties props);
            [DllImport(Library)] static extern int ctlEnumTemperatureSensors(IntPtr device, ref uint count, [Out] IntPtr[] sensors);
            [DllImport(Library)] static extern int ctlTemperatureGetProperties(IntPtr sensor, ref SensorInfo info);
            [DllImport(Library)] static extern int ctlTemperatureGetState(IntPtr sensor, out double degrees);
            [DllImport(Library)] static extern int ctlPowerTelemetryGetV2(IntPtr device, [In, Out] byte[] sample);
            [DllImport(Library)] static extern int ctlPowerTelemetryGet(IntPtr device, [In, Out] byte[] sample);

            IntPtr device, gpuSensor, globalSensor;
            readonly byte[] data = new byte[1024];
            bool legacy, noTelemetry;
            double lastTime = -1, lastEnergy = -1, lastActive = -1;

            public static IntPtr Open(List<Adapter> adapters)
            {
                if (IntPtr.Size != 8) return IntPtr.Zero;
                IntPtr api = IntPtr.Zero, id = IntPtr.Zero;
                try
                {
                    Init init = new Init { Size = 36, AppVersion = 1 << 16, Flags = 1 }; // enable Level Zero telemetry
                    if (ctlInit(ref init, out api) != 0) return IntPtr.Zero;
                    uint count = 0;
                    if (ctlEnumerateDevices(api, ref count, null) != 0 || count == 0 || count > 64) return api;
                    IntPtr[] devices = new IntPtr[count];
                    if (ctlEnumerateDevices(api, ref count, devices) != 0) return api;
                    id = Marshal.AllocHGlobal(8);
                    foreach (IntPtr d in devices)
                    {
                        if (d == IntPtr.Zero) continue;
                        Marshal.WriteInt64(id, 0);
                        Properties props = new Properties { Size = 320, Id = id, IdSize = 8 };
                        if (ctlGetDeviceProperties(d, ref props) != 0 || props.Type != 1 || props.Vendor != 0x8086) continue;
                        string luid = AdapterId((uint)Marshal.ReadInt32(id), Marshal.ReadInt32(id, 4));
                        Adapter a = adapters.FirstOrDefault(x => x.Vendor == 0x8086 && x.Luid == luid);
                        if (a == null) continue;
                        a.Intel = new IntelSensors { device = d };
                        a.Intel.FindSensors();
                    }
                }
                catch { }   // optional driver, missing or incomplete exports
                finally { if (id != IntPtr.Zero) Marshal.FreeHGlobal(id); }
                return api;
            }

            public static void Close(IntPtr api) { try { ctlClose(api); } catch { } }

            void FindSensors()
            {
                try
                {
                    uint count = 0;
                    if (ctlEnumTemperatureSensors(device, ref count, null) != 0 || count == 0 || count > 64) return;
                    IntPtr[] sensors = new IntPtr[count];
                    if (ctlEnumTemperatureSensors(device, ref count, sensors) != 0) return;
                    foreach (IntPtr s in sensors)
                    {
                        SensorInfo info = new SensorInfo { Size = 24 };
                        if (s == IntPtr.Zero || ctlTemperatureGetProperties(s, ref info) != 0) continue;
                        if (info.Type == 1) gpuSensor = s;
                        if (info.Type == 0) globalSensor = s; // device maximum, never a memory-only or minimum sensor
                    }
                }
                catch { }
            }

            static float Temperature(IntPtr sensor)
            {
                if (sensor == IntPtr.Zero) return 0;
                double degrees;
                try { if (ctlTemperatureGetState(sensor, out degrees) == 0) return U.Temperature((float)degrees); } catch { }
                return 0;
            }

            // ctl_oc_telemetry_item_t: supported, units, data type, then the 8-byte value union.
            // Ignore unsupported fields and unexpected units rather than displaying zeroes.
            double Item(int offset, int units)
            {
                if (data[offset] == 0 || BitConverter.ToInt32(data, offset + 4) != units) return -1;
                int i = offset + 16;
                double value;
                switch (BitConverter.ToInt32(data, offset + 8))
                {
                    case 4: value = BitConverter.ToInt32(data, i); break;
                    case 5: value = BitConverter.ToUInt32(data, i); break;
                    case 6: value = BitConverter.ToInt64(data, i); break;
                    case 7: value = BitConverter.ToUInt64(data, i); break;
                    case 8: value = BitConverter.ToSingle(data, i); break;
                    case 9: value = BitConverter.ToDouble(data, i); break;
                    default: return -1;
                }
                return value >= 0 && !double.IsInfinity(value) ? value : -1;
            }

            bool Sample()
            {
                if (noTelemetry) return false;
                // IGCL's two telemetry layouts share the same prefix through VRAM temperature.
                Array.Clear(data, 0, data.Length);
                if (!legacy)
                {
                    data[0] = 0xf8; data[1] = 3; data[4] = 1; // sizeof(ctl_power_telemetry_v2_t) = 1016
                    try
                    {
                        int result = ctlPowerTelemetryGetV2(device, data);
                        if (result == 0) return true;
                        // Only switch permanently for unsupported versions/features. A GPU in D3 can recover.
                        if (result != 0x40000009 && result != 0x4000000a && result != 0x40000015 &&
                            result != 0x4000000f && result != 0x40000010) return false;
                    }
                    catch (EntryPointNotFoundException) { }
                    legacy = true;
                    Array.Clear(data, 0, data.Length);
                }
                data[1] = 4; // sizeof(ctl_power_telemetry_t) = 1024, version 0
                try { return ctlPowerTelemetryGet(device, data) == 0; }
                catch (EntryPointNotFoundException) { noTelemetry = true; return false; }
            }

            void Apply(Perf p)
            {
                if (p.Temp <= 0) p.Temp = U.Temperature((float)Item(104, 5));
                p.MemoryTemp = U.Temperature((float)Item(352, 5));
                double clock = Item(80, 0), memory = Item(256, 0);
                if (p.Clock <= 0 && clock > 0 && clock < 20000) p.Clock = clock;
                if (p.MemClock <= 0 && memory > 0 && memory < 50000) p.MemClock = memory;
                double fan = Item(legacy ? 688 : 680, 9);
                if (p.FanRpm <= 0 && fan > 0 && fan < 50000) p.FanRpm = (int)fan;

                // Seconds and joules are cumulative. Rebase on reset, missing values or resume.
                double time = Item(8, 7), energy = Item(32, 6), active = Item(128, 7);
                double dt = time - lastTime;
                if (lastTime >= 0 && dt > 0 && dt < 30)
                {
                    double watts = (energy - lastEnergy) / dt;
                    if (lastEnergy >= 0 && watts > 0 && watts < 2000) p.Watts = (float)watts;
                    double load = (active - lastActive) / dt;
                    if (lastActive >= 0 && load >= 0 && load <= 1.01) p.Load = (int)Math.Round(100 * Math.Min(1, load));
                }
                lastTime = time; lastEnergy = energy; lastActive = active;
            }

            public void Read(Perf p)
            {
                bool needTemp = p.Temp <= 0;
                if (Sample()) Apply(p);
                if (p.Temp <= 0) p.Temp = Temperature(gpuSensor);
                if (p.Temp <= 0) p.Temp = Temperature(globalSensor);
                if (needTemp && p.Temp > 0) p.Source = "IGCL";
            }
        }

        static string AdapterId(uint low, int high)
        {
            return "0X" + high.ToString("X8") + "_0X" + low.ToString("X8");
        }

        // What the graphics kernel reports for an adapter (WDDM 2.4+, the values Task Manager uses); zeros where unknown.
        static Perf Query(string luid, Adapter adapter)
        {
            Perf p = new Perf();
            try
            {
                string[] parts = luid.Split('_');
                Native.D3DKMT_OPENADAPTERFROMLUID open = new Native.D3DKMT_OPENADAPTERFROMLUID();
                open.LuidHigh = Convert.ToInt32(parts[0].Substring(2), 16);
                open.LuidLow = Convert.ToUInt32(parts[1].Substring(2), 16);
                if (Native.D3DKMTOpenAdapterFromLuid(ref open) != 0) return p;
                IntPtr buf = Marshal.AllocHGlobal(64);
                try
                {
                    Native.D3DKMT_QUERYADAPTERINFO q = new Native.D3DKMT_QUERYADAPTERINFO();
                    q.hAdapter = open.hAdapter; q.pData = buf;
                    if (adapter != null && adapter.Pci == null)
                    {
                        // D3DKMT_ADAPTERADDRESS. Names and enumeration order need not match across APIs.
                        q.Type = 6; q.Size = 12;
                        if (Native.D3DKMTQueryAdapterInfo(ref q) == 0)
                            adapter.Pci = U.Pci(Marshal.ReadInt32(buf), Marshal.ReadInt32(buf, 4), Marshal.ReadInt32(buf, 8));
                    }
                    for (int i = 0; i < 64; i += 4) Marshal.WriteInt32(buf, i, 0);
                    q.Type = 62; q.Size = 64;
                    // D3DKMT_ADAPTER_PERFDATA: MemoryFrequency (Hz) at 8, FanRPM at 48, Temperature (tenths of a degree) at 56.
                    if (Native.D3DKMTQueryAdapterInfo(ref q) == 0)
                    {
                        p.MemClock = Marshal.ReadInt64(buf, 8) / 1e6;
                        p.FanRpm = Marshal.ReadInt32(buf, 48);
                        p.Temp = U.Temperature(Marshal.ReadInt32(buf, 56) / 10f);
                    }
                    // D3DKMT_NODE_PERFDATA per engine: Frequency (Hz) at 8; the fastest engine is the GPU clock.
                    q.Type = 61; q.Size = 56;
                    for (int node = 0; node < 16; node++)
                    {
                        for (int i = 0; i < 64; i += 4) Marshal.WriteInt32(buf, i, 0);
                        Marshal.WriteInt32(buf, 0, node);
                        if (Native.D3DKMTQueryAdapterInfo(ref q) != 0) break;
                        p.Clock = Math.Max(p.Clock, Marshal.ReadInt64(buf, 8) / 1e6);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    Native.D3DKMT_CLOSEADAPTER close = new Native.D3DKMT_CLOSEADAPTER();
                    close.hAdapter = open.hAdapter;
                    Native.D3DKMTCloseAdapter(ref close);
                }
            }
            catch { }
            return p;
        }

        void AddNvidia(Adapter a, Perf p, bool needLoad)
        {
            if (!nvml) return;
            IntPtr d = a.Nvidia;
            if (d == IntPtr.Zero)
            {
                if (a.Pci != null) try { if (Native.nvmlDeviceGetHandleByPciBusId_v2(a.Pci, out d) != 0) d = IntPtr.Zero; } catch { }
                if (d == IntPtr.Zero)
                {
                    // Index matching is safe only when both sides see a single NVIDIA GPU.
                    uint n;
                    try
                    {
                        if (adapters.Count(x => x.Vendor == 0x10de) != 1 || Native.nvmlDeviceGetCount_v2(out n) != 0 ||
                            n != 1 || Native.nvmlDeviceGetHandleByIndex_v2(0, out d) != 0) return;
                    }
                    catch { return; }
                }
                a.Nvidia = d;
            }
            uint v;
            if (p.Temp <= 0)
            {
                try
                {
                    if (Native.nvmlDeviceGetTemperature(d, 0, out v) == 0)
                    {
                        p.Temp = U.Temperature(v);
                        p.Source = "NVML";
                    }
                }
                catch { }
            }
            if (p.Clock <= 0) try { if (Native.nvmlDeviceGetClockInfo(d, 0, out v) == 0) p.Clock = v; } catch { }
            if (p.MemClock <= 0) try { if (Native.nvmlDeviceGetClockInfo(d, 2, out v) == 0) p.MemClock = v; } catch { }
            if (needLoad)
            {
                Native.NvUtilization rates;
                try { if (Native.nvmlDeviceGetUtilizationRates(d, out rates) == 0 && rates.Gpu <= 100) p.Load = (int)rates.Gpu; } catch { }
            }
            try { if (Native.nvmlDeviceGetPowerUsage(d, out v) == 0) p.Watts = v / 1000f; } catch { }
            try { if (Native.nvmlDeviceGetEnforcedPowerLimit(d, out v) == 0) p.WattsLimit = v / 1000f; } catch { }
            try { if (Native.nvmlDeviceGetFanSpeed(d, out v) == 0) p.FanPercent = (int)v; } catch { }
        }

        static void AddAmd(Adapter a, Perf p)
        {
            AmdSensors s = AmdSensors.Find(a.Pci);
            if (s == null) return;
            if (p.Temp <= 0)
            {
                p.Temp = s.GpuTemperature();
                p.Source = "ADL";
            }
            p.Hotspot = U.Temperature(s.Read(27));
            if (p.Clock <= 0) p.Clock = s.Read(1);
            if (p.MemClock <= 0) p.MemClock = s.Read(2);
            if (p.FanRpm <= 0) p.FanRpm = s.Read(14);
            p.FanPercent = s.Read(15);
            p.Load = s.Read(19);
            // ASIC power on APUs can include the CPU. Prefer graphics-only watts.
            p.Watts = s.Read(30);
            p.PowerLabel = "Graphics power";
            if (p.Watts < 0) { p.Watts = s.Read(23); p.PowerLabel = "ASIC power"; }
        }

        void ReadAdapters()
        {
            List<Adapter> list = new List<Adapter>();
            try
            {
                Guid iid = typeof(Native.IDXGIFactory).GUID;
                Native.IDXGIFactory factory;
                if (Native.CreateDXGIFactory1(ref iid, out factory) >= 0 && factory != null)
                {
                    for (uint i = 0; i < 16; i++)
                    {
                        Native.IDXGIAdapter a;
                        if (factory.EnumAdapters(i, out a) < 0 || a == null) break;
                        Native.DXGI_ADAPTER_DESC d;
                        if (a.GetDesc(out d) >= 0)
                        {
                            Adapter ad = new Adapter();
                            ad.Luid = AdapterId(d.LuidLow, d.LuidHigh);
                            ad.Name = (d.Description ?? "").Trim();
                            ad.Vendor = d.VendorId;
                            ad.Vram = (long)d.DedicatedVideoMemory.ToUInt64();
                            ad.Software = d.VendorId == 0x1414 && d.DeviceId == 0x8c;
                            int same = list.Count(x => x.Name == ad.Name || x.Name.StartsWith(ad.Name + " #"));
                            if (same > 0) ad.Name += " #" + (same + 1);   // two identical cards
                            if (!list.Any(x => x.Luid == ad.Luid)) list.Add(ad);
                        }
                        Marshal.ReleaseComObject(a);
                    }
                    Marshal.ReleaseComObject(factory);
                }
            }
            catch { adaptersRead = DateTime.UtcNow; return; }
            adaptersRead = DateTime.UtcNow;
            if (list.Count == 0 || adapters.Select(x => x.Luid).SequenceEqual(list.Select(x => x.Luid))) return;
            CloseDrivers();
            adapters = list;
            Hybrid = adapters.Count(a => !a.Software) > 1;
            if (adapters.Any(a => a.Vendor == 0x1002)) AmdSensors.Open();
            if (adapters.Any(a => a.Vendor == 0x8086)) intelApi = IntelSensors.Open(adapters);
            if (adapters.Any(a => a.Vendor == 0x10de))
                try { nvml = Native.nvmlInit_v2() == 0; } catch { }
        }

        Adapter Find(string luid) { return adapters.FirstOrDefault(a => a.Luid == luid); }

        // Names of the real GPUs, for the selection menu.
        public List<string> AdapterNames()
        {
            lock (App.Sync) return adapters.Where(a => !a.Software).Select(a => a.Name).ToList();
        }

        static string Luid(string instance)
        {
            int a = instance.IndexOf("luid_"), b = instance.IndexOf("_phys");
            return (a < 0 || b < a ? instance : instance.Substring(a + 5, b - a - 5)).ToUpperInvariant();
        }

        public override void Update(double dt)
        {
            // Like Task Manager: per adapter, sum each engine over all processes and take the busiest engine.
            Dictionary<string, float> sums = new Dictionary<string, float>();
            Dictionary<string, CounterSample> cur = new Dictionary<string, CounterSample>();
            SortedDictionary<string, float> u = new SortedDictionary<string, float>();
            SortedDictionary<string, long> m = new SortedDictionary<string, long>();

            InstanceDataCollectionCollection data = null;
            if (eng != null) try { data = eng.ReadCategory(); } catch { }
            if (data != null && data.Contains("Utilization Percentage"))
            {
                foreach (InstanceData d in data["Utilization Percentage"].Values)
                {
                    string inst = d.InstanceName;
                    cur[inst] = d.Sample;
                    string luid = Luid(inst);
                    if (!u.ContainsKey(luid)) u[luid] = 0;
                    CounterSample p;
                    if (!prev.TryGetValue(inst, out p)) continue;
                    float v;
                    try { v = CounterSample.Calculate(p, d.Sample); } catch { continue; }
                    if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                    int e = inst.IndexOf("_eng_");
                    string key = luid + "|" + (e < 0 ? "" : inst.Substring(e));
                    float old;
                    sums.TryGetValue(key, out old);
                    sums[key] = old + v;
                }
            }
            prev = cur;
            foreach (KeyValuePair<string, float> s in sums)
            {
                string luid = s.Key.Substring(0, s.Key.IndexOf('|'));
                u[luid] = Math.Max(u[luid], Math.Min(100, s.Value));
            }
            shared.Clear();
            if (mem != null)
            {
                try
                {
                    InstanceDataCollectionCollection md = mem.ReadCategory();
                    if (md.Contains("Dedicated Usage"))
                        foreach (InstanceData d in md["Dedicated Usage"].Values) m[Luid(d.InstanceName)] = d.RawValue;
                    if (md.Contains("Shared Usage"))
                        foreach (InstanceData d in md["Shared Usage"].Values) shared[Luid(d.InstanceName)] = d.RawValue;
                }
                catch { }
            }
            // Recheck even without performance counters (driver restart, eGPU removal).
            if ((DateTime.UtcNow - adaptersRead).TotalSeconds > 30) ReadAdapters();

            Dictionary<string, Perf> pf = new Dictionary<string, Perf>();
            // An idle adapter may have no engine instances at all.
            foreach (string luid in adapters.Select(a => a.Luid).Union(u.Keys).Union(m.Keys).Union(shared.Keys).ToArray())
            {
                Adapter a = Find(luid);
                if (a != null && a.Software) continue;
                Perf p = Query(luid, a);
                if (a != null && a.Vendor == 0x10de) AddNvidia(a, p, !u.ContainsKey(luid));
                if (a != null && a.Vendor == 0x1002) AddAmd(a, p);
                if (a != null && a.Intel != null) a.Intel.Read(p);
                if (!u.ContainsKey(luid) && p.Load >= 0 && p.Load <= 100) u[luid] = p.Load;
                pf[luid] = p;
            }
            util = u; used = m; perf = pf;

            // A chosen GPU shows its own values; otherwise the icon shows the busiest load or the highest temperature.
            shown = Selected.Length == 0 ? null : adapters.FirstOrDefault(a => a.Name == Selected);
            float load = -1, temp = 0, watts = 0, limit = 0, memory = -1;
            double clock = 0;
            Busy = false;
            foreach (KeyValuePair<string, Perf> kv in pf)
            {
                float v;
                bool measured = u.TryGetValue(kv.Key, out v);
                if (v >= 30 || kv.Value.Temp >= 80 || kv.Value.Hotspot >= 90) Busy = true;
                if (shown != null && kv.Key != shown.Luid) continue;
                if (measured) load = Math.Max(load, v);
                temp = Math.Max(temp, kv.Value.Temp);
                clock = Math.Max(clock, kv.Value.Clock);
                if (kv.Value.Watts > watts) { watts = kv.Value.Watts; limit = kv.Value.WattsLimit; }
                Adapter a = Find(kv.Key);
                long bytes;
                if (a != null && a.Vram > 0 && m.TryGetValue(kv.Key, out bytes)) memory = Math.Max(memory, Math.Min(100, 100f * bytes / a.Vram));
            }
            iconLoad = load; iconTemp = temp; iconClock = clock; iconMem = memory;
            iconWatts = watts;
            peakClock = Math.Max(peakClock, clock);
            peakWatts = Math.Max(peakWatts, Math.Max(watts, limit));
            if ((DateTime.UtcNow - prefsRead).TotalSeconds >= 10)
            {
                prefsRead = DateTime.UtcNow;
                Hybrid = adapters.Count(a => !a.Software) > 1;
                highPerf = GpuPrefs.HighPerformance().Count;
                everyday = GpuPrefs.EverydayOnHighPerformance();
            }
            int pct = (int)Math.Round(load);
            Tooltip = "GPU " + (load >= 0 ? pct + "%" : "n/a") + (temp > 0 ? ", " + U.Celsius(temp) : "") + (shown != null ? " - " + shown.Name : "")
                + (Hybrid && everyday.Count > 0 ? "\n☝ Graphics hint" : "");
            Present(this, Reading);
        }

        public override void Present(Module t, int n)
        {
            switch (Readings[n])
            {
                case "Temperature": t.ShowTemperature(iconTemp); break;
                case "Clock":
                    if (iconClock <= 0) { t.ShowMissing(); break; }
                    t.ShowAmount((float)iconClock / 1000f, (float)peakClock / 1000f, (iconClock / 1000).ToString("0.0"), "G", U.Mhz(iconClock));
                    break;
                case "Power":
                    if (iconWatts <= 0) { t.ShowMissing(); break; }
                    t.ShowAmount(iconWatts, peakWatts, iconWatts.ToString("0"), "W", iconWatts.ToString("0.0") + " W");
                    break;
                case "Memory used":
                    if (iconMem < 0) t.ShowMissing(); else t.ShowPercent(iconMem);
                    break;
                default:
                    if (iconLoad < 0) t.ShowMissing(); else t.ShowPercent((float)Math.Round(iconLoad));
                    break;
            }
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            // Graphics card with two fans and its slot connector.
            Outline(g, p, r, 0.05f, 0.19f, 0.9f, 0.52f);
            g.FillEllipse(b, Box(r, null, 0.2f, 0.35f, 0.2f, 0.2f));
            g.FillEllipse(b, Box(r, null, 0.6f, 0.35f, 0.2f, 0.2f));
            g.FillRectangle(b, Box(r, null, 0.23f, 0.71f, 0.37f, 0.16f));
        }

        public override void Details(List<string[]> rows)
        {
            rows.Add(new[] { "Icon shows", shown != null ? shown.Name : (Shown == 1 ? "Busiest GPU" : Shown == 2 ? "Hottest GPU" : "Highest of all GPUs") });
            int i = 0;
            foreach (string luid in perf.Keys.OrderBy(x => x))
            {
                Adapter a = Find(luid);
                if (a != null && a.Software) continue;
                float u; long m;
                rows.Add(new[] { a != null ? a.Name : "Adapter " + i, null });
                rows.Add(new[] { "Load", util.TryGetValue(luid, out u) ? u.ToString("0") + "%" : "n/a" });
                Perf p = perf[luid];
                if (p.Clock > 0) rows.Add(new[] { "Clock", U.Mhz(p.Clock) });
                if (p.MemClock > 0) rows.Add(new[] { "Memory clock", U.Mhz(p.MemClock) });
                if (p.Temp > 0) rows.Add(new[] { "Temperature (" + p.Source + ")", U.Celsius(p.Temp) });
                else rows.Add(new[] { "Temperature", "n/a" });
                if (p.Hotspot > 0) rows.Add(new[] { "Hotspot", U.Celsius(p.Hotspot) });
                if (p.MemoryTemp > 0) rows.Add(new[] { "Memory temperature", U.Celsius(p.MemoryTemp) });
                if (p.Watts > 0) rows.Add(new[] { p.PowerLabel, p.Watts.ToString("0.0") + " W" + (p.WattsLimit > 0 ? " of " + p.WattsLimit.ToString("0") + " W" : "") });
                if (p.FanPercent >= 0) rows.Add(new[] { "Fan", p.FanPercent + "%" + (p.FanRpm > 0 ? " (" + p.FanRpm + " rpm)" : "") });
                else if (p.FanRpm > 0) rows.Add(new[] { "Fan", p.FanRpm + " rpm" });
                if (used.TryGetValue(luid, out m))
                    rows.Add(new[] { "Dedicated memory", a != null && a.Vram > 0 ? U.Bytes(m) + " of " + U.Bytes(a.Vram) : U.Bytes(m) });
                if (shared.TryGetValue(luid, out m)) rows.Add(new[] { "Shared memory", U.Bytes(m) });
                i++;
            }
            if (Hybrid)
            {
                rows.Add(new[] { "Graphics preference", null });
                rows.Add(new[] { "Apps set to high performance", highPerf.ToString() });
                if (everyday.Count > 0)
                {
                    rows.Add(new[] { Hint, GpuPrefs.Hint(everyday) });
                    rows.Add(new[] { Link, "Let Windows decide for " + (everyday.Count == 1 ? "this app" : "these apps"), "gpureset" });
                }
                rows.Add(new[] { Link, "Open graphics settings", "gpusettings" });
            }
        }

        public override void Action(string id)
        {
            if (id == "gpusettings") { try { Process.Start("ms-settings:display-advancedgraphics"); } catch { } return; }
            if (id != "gpureset") return;
            GpuPrefs.Reset();
            highPerf = GpuPrefs.HighPerformance().Count;
            everyday = GpuPrefs.EverydayOnHighPerformance();
        }
    }

    class RamModule : Module
    {
        Native.MEMORYSTATUSEX ms;

        public RamModule()
        {
            Name = "Memory"; Label = "RAM"; Color = Color.FromArgb(52, 199, 89); WantsProcesses = true;
        }

        public override void Update(double dt)
        {
            ms.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            Native.GlobalMemoryStatusEx(ref ms);
            Value = ms.ullTotalPhys == 0 ? 0 : 1f - (float)ms.ullAvailPhys / ms.ullTotalPhys;
            int pct = (int)Math.Round(Value * 100);
            IconText = pct.ToString(); IconUnit = "%"; BigText = pct + "%";
            Tooltip = "Memory " + pct + "% (" + U.Bytes(ms.ullTotalPhys - ms.ullAvailPhys) + " of " + U.Bytes(ms.ullTotalPhys) + ")";
            Push(pct);
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            // Memory module with contact pins.
            Outline(g, p, r, 0.05f, 0.17f, 0.9f, 0.36f);
            foreach (float t in new[] { 0.2f, 0.4f, 0.6f, 0.8f }) Line(g, p, r, t, 0.53f, t, 0.85f);
        }

        public override void Details(List<string[]> rows)
        {
            rows.Add(new[] { "Used", U.Bytes(ms.ullTotalPhys - ms.ullAvailPhys) });
            rows.Add(new[] { "Available", U.Bytes(ms.ullAvailPhys) });
            rows.Add(new[] { "Total", U.Bytes(ms.ullTotalPhys) });
            rows.Add(new[] { "Committed", U.Bytes(ms.ullTotalPageFile - ms.ullAvailPageFile) + " / " + U.Bytes(ms.ullTotalPageFile) });
            rows.Add(new[] { "Top processes", null });
            foreach (KeyValuePair<string, double> p in Procs.TopMem) rows.Add(new[] { p.Key, U.Bytes(p.Value) });
        }
    }

    class DiskModule : Module
    {
        // One physical disk; the PhysicalDisk counter instances are named like "0 C: D:" (number, then its letters).
        class Drive
        {
            public int Num;
            public string Model;
            public string[] Letters;
            public bool Hdd;   // reports a seek penalty: a spinning disk
            public PerformanceCounter Read, Write, Idle;
            public float R, W, Active = -1, Temp;
            public long Size, Free;
            public string Title { get { return Model + (Letters.Length > 0 ? " (" + string.Join(" ", Letters) + ")" : ""); } }
        }

        List<Drive> list = new List<Drive>();
        string[] instances = new string[0];
        DateTime listRead = DateTime.MinValue;
        PerformanceCounter totalRead, totalWrite;
        float r, w, active = -1, temp, used, peakRate, totalR, totalW;
        string shownName = "";
        List<string[]> volumes = new List<string[]>();   // fixed volumes on no listed disk
        string sys = Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\');
        Dictionary<int, string> models = new Dictionary<int, string>();
        Dictionary<int, bool> spinning = new Dictionary<int, bool>();
        HashSet<int> noTemp = new HashSet<int>();           // drives that do not report a temperature (most USB drives)

        // Which disk the icons follow: "" = the system drive, "*" = all drives together, else a disk's model name.
        // Stored by model because disk numbers change when drives are plugged in.
        public string Selected = "";

        public DiskModule()
        {
            Name = "Disk"; Label = "SSD"; Color = Color.FromArgb(255, 159, 10); HistoryMax = 0;
            Readings = new[] { "Used space", "Active time", "Temperature", "Read + write" };
            try
            {
                totalRead = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
                totalWrite = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
                totalRead.NextValue(); totalWrite.NextValue();
            }
            catch { totalRead = totalWrite = null; }
            ReadDrives();
        }

        // Re-enumerates the disks when the counter instances change (a drive plugged in or removed).
        void ReadDrives()
        {
            listRead = DateTime.UtcNow;
            string[] names;
            try { names = new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames().Where(x => x != "_Total").OrderBy(x => x).ToArray(); }
            catch { return; }
            if (names.SequenceEqual(instances)) return;
            instances = names;
            foreach (Drive d in list) foreach (PerformanceCounter c in new[] { d.Read, d.Write, d.Idle }) if (c != null) c.Dispose();
            List<Drive> fresh = new List<Drive>();
            foreach (string n in names)
            {
                string[] parts = n.Split(' ');
                int num;
                if (!int.TryParse(parts[0], out num)) continue;
                Drive d = new Drive { Num = num, Letters = parts.Skip(1).Where(x => x.Length > 0).ToArray() };
                d.Model = Model(num);
                d.Hdd = Spinning(num);
                try
                {
                    d.Read = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", n);
                    d.Write = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", n);
                    // "Active time" as in Task Manager: the share of time the disk was busy.
                    d.Idle = new PerformanceCounter("PhysicalDisk", "% Idle Time", n);
                    d.Read.NextValue(); d.Write.NextValue(); d.Idle.NextValue();
                }
                catch { d.Read = d.Write = d.Idle = null; }
                fresh.Add(d);
            }
            list = fresh.OrderBy(x => x.Num).ToList();
        }

        static IntPtr Open(int n) { return Native.CreateFile(@"\\.\PhysicalDrive" + n, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }

        // IOCTL_STORAGE_QUERY_PROPERTY with the given property id; null if the drive does not answer.
        static byte[] Query(IntPtr h, int property)
        {
            byte[] query = new byte[12], o = new byte[1024];   // STORAGE_PROPERTY_QUERY
            BitConverter.GetBytes(property).CopyTo(query, 0);
            int ret;
            if (!Native.DeviceIoControl(h, 0x2D1400, query, query.Length, o, o.Length, out ret, IntPtr.Zero)) return null;
            Array.Resize(ref o, ret);
            return o;
        }

        string Model(int n)
        {
            string model;
            if (models.TryGetValue(n, out model)) return model;
            model = "Disk " + n;
            IntPtr h = Open(n);
            if (h != new IntPtr(-1))
            {
                try
                {
                    // STORAGE_DEVICE_DESCRIPTOR: vendor id offset at byte 12, product id offset at 16.
                    byte[] o = Query(h, 0);
                    if (o != null && o.Length > 20)
                    {
                        string vendor = Text(o, BitConverter.ToInt32(o, 12)), product = Text(o, BitConverter.ToInt32(o, 16));
                        if (product.Length > 0)
                            model = vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " + product : product;
                    }
                }
                finally { Native.CloseHandle(h); }
            }
            return models[n] = model;
        }

        static string Text(byte[] o, int off)
        {
            if (off <= 0 || off >= o.Length) return "";
            int end = off;
            while (end < o.Length && o[end] != 0) end++;
            return Encoding.ASCII.GetString(o, off, end - off).Trim();
        }

        bool Spinning(int n)
        {
            bool hdd;
            if (spinning.TryGetValue(n, out hdd)) return hdd;
            IntPtr h = Open(n);
            if (h != new IntPtr(-1))
            {
                try
                {
                    // StorageDeviceSeekPenaltyProperty: DEVICE_SEEK_PENALTY_DESCRIPTOR.IncursSeekPenalty at byte 8.
                    // Drives (and USB bridges) that do not answer count as SSDs.
                    byte[] o = Query(h, 7);
                    hdd = o != null && o.Length >= 9 && o[8] != 0;
                }
                finally { Native.CloseHandle(h); }
            }
            return spinning[n] = hdd;
        }

        // Temperature of \\.\PhysicalDriveN in °C (NVMe and most internal SATA drives); 0 if unknown.
        float DriveTemperature(int n)
        {
            if (noTemp.Contains(n)) return 0;
            IntPtr h = Open(n);
            if (h == new IntPtr(-1)) { noTemp.Add(n); return 0; }
            try
            {
                // StorageDeviceTemperatureProperty, STORAGE_TEMPERATURE_DATA_DESCRIPTOR:
                // InfoCount at 12, first sensor's Temperature at 24 + 2.
                byte[] o = Query(h, 52);
                if (o == null || o.Length < 28 || BitConverter.ToUInt16(o, 12) == 0) { noTemp.Add(n); return 0; }
                short c = BitConverter.ToInt16(o, 26);
                return c > 0 && c < 150 ? c : 0;
            }
            finally { Native.CloseHandle(h); }
        }

        // The disk entries for the selection menu: { key, text }.
        public List<string[]> DriveChoices()
        {
            lock (App.Sync)
            {
                List<string[]> c = new List<string[]>();
                c.Add(new[] { "", "System drive (" + sys + ")" });
                c.Add(new[] { "*", "All drives" });
                foreach (Drive d in list) c.Add(new[] { d.Model, d.Title + (d.Hdd ? " - HDD" : "") });
                return c;
            }
        }

        Drive SystemDrive { get { return list.FirstOrDefault(d => d.Letters.Any(x => string.Equals(x, sys, StringComparison.OrdinalIgnoreCase))); } }

        public override void Update(double dt)
        {
            if ((DateTime.UtcNow - listRead).TotalSeconds > 30) ReadDrives();
            foreach (Drive d in list) { d.Size = d.Free = 0; }
            List<string[]> loose = new List<string[]>();
            foreach (DriveInfo v in DriveInfo.GetDrives())
            {
                try
                {
                    if (v.DriveType != DriveType.Fixed || !v.IsReady) continue;
                    string letter = v.Name.TrimEnd('\\');
                    Drive d = list.FirstOrDefault(x => x.Letters.Any(l => string.Equals(l, letter, StringComparison.OrdinalIgnoreCase)));
                    if (d != null) { d.Size += v.TotalSize; d.Free += v.TotalFreeSpace; continue; }
                    string name = letter + (string.IsNullOrEmpty(v.VolumeLabel) ? "" : " " + v.VolumeLabel);
                    loose.Add(new[] { name, U.Bytes(v.TotalFreeSpace) + " free of " + U.Bytes(v.TotalSize) });
                }
                catch { }
            }
            volumes = loose;
            foreach (Drive d in list)
            {
                if (d.Read != null)
                {
                    try { d.R = d.Read.NextValue(); d.W = d.Write.NextValue(); } catch { d.R = d.W = 0; }
                    try { d.Active = Math.Max(0, Math.Min(100, 100 - d.Idle.NextValue())); } catch { d.Active = -1; }
                }
                d.Temp = DriveTemperature(d.Num);
            }
            if (totalRead != null) try { totalR = totalRead.NextValue(); totalW = totalWrite.NextValue(); } catch { }
            ShowSelected();
        }

        // Puts the selected disk's last sample on the icons.
        public void ShowSelected()
        {
            Drive one = Selected == "*" ? null : (Selected.Length > 0 ? list.FirstOrDefault(d => d.Model == Selected) : null) ?? SystemDrive;
            if (one != null)
            {
                r = one.R; w = one.W; active = one.Active; temp = one.Temp;
                used = one.Size > 0 ? 1f - (float)one.Free / one.Size : 0;
                shownName = one.Title;
                Label = one.Hdd ? "HDD" : "SSD";
            }
            else
            {
                r = totalR; w = totalW;
                active = list.Count == 0 ? -1 : list.Max(d => d.Active);
                temp = list.Count == 0 ? 0 : list.Max(d => d.Temp);
                long size = list.Sum(d => d.Size), free = list.Sum(d => d.Free);
                used = size > 0 ? 1f - (float)free / size : 0;
                shownName = "All drives";
                Label = list.Count > 0 && list.All(d => d.Hdd) ? "HDD" : "SSD";
            }
            Busy = list.Any(d => d.Active >= 30);

            int pct = (int)Math.Round(used * 100);
            peakRate = Math.Max(peakRate, r + w);
            Tooltip = (one != null ? "Disk " + string.Join(" ", one.Letters) : "All drives") + " " + pct + "% used"
                + (active >= 0 ? ", " + active.ToString("0") + "% active" : "") + (temp > 0 ? ", " + U.Celsius(temp) : "");
            Present(this, Reading);
        }

        public override void Present(Module t, int n)
        {
            switch (Readings[n])
            {
                case "Active time":
                    if (active < 0) t.ShowMissing(); else t.ShowPercent(active);
                    break;
                case "Temperature": t.ShowTemperature(temp); break;
                case "Read + write":
                {
                    // 1 decimal below 10 (e.g. "2.5 M"), then whole numbers; units K, M, G per second.
                    double v = (r + w) / 1024.0;
                    string unit = "K";
                    if (v >= 1000) { v /= 1024; unit = "M"; }
                    if (v >= 1000) { v /= 1024; unit = "G"; }
                    t.ShowAmount(r + w, peakRate, v < 10 && v > 0 ? v.ToString("0.0") : v.ToString("0"), unit, U.Bytes(r + w) + "/s");
                    break;
                }
                default:
                    // Used space on the icon; the chart shows the disk traffic, since used space hardly moves.
                    int pct = (int)Math.Round(used * 100);
                    t.Value = used; t.HistoryMax = 0;
                    t.IconText = pct.ToString(); t.IconUnit = "%"; t.BigText = pct + "%";
                    t.Push(r + w);
                    break;
            }
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            if (Label == "HDD")
            {
                // Hard disk: case with a platter and its spindle, and a strip at the bottom.
                Outline(g, p, r, 0.1f, 0.04f, 0.8f, 0.92f);
                g.DrawEllipse(p, Box(r, p, 0.24f, 0.14f, 0.52f, 0.52f));
                g.FillEllipse(b, Box(r, null, 0.43f, 0.33f, 0.14f, 0.14f));
                Line(g, p, r, 0.3f, 0.82f, 0.7f, 0.82f);
                return;
            }
            RectangleF top = Box(r, p, 0.17f, 0.08f, 0.66f, 0.34f);
            RectangleF bottom = Box(r, p, 0.17f, 0.58f, 0.66f, 0.34f);
            g.DrawEllipse(p, top);
            g.DrawArc(p, bottom, 0, 180);
            g.DrawLine(p, top.Left, top.Top + top.Height / 2, bottom.Left, bottom.Top + bottom.Height / 2);
            g.DrawLine(p, top.Right, top.Top + top.Height / 2, bottom.Right, bottom.Top + bottom.Height / 2);
        }

        public override void Details(List<string[]> rows)
        {
            rows.Add(new[] { "Icon shows", shownName });
            rows.Add(new[] { "Read", U.Bytes(r) + "/s" });
            rows.Add(new[] { "Write", U.Bytes(w) + "/s" });
            foreach (Drive d in list)
            {
                rows.Add(new[] { d.Title, null });
                if (d.Size > 0) rows.Add(new[] { (d.Hdd ? "HDD" : "SSD") + " space", U.Bytes(d.Free) + " free of " + U.Bytes(d.Size) });
                else rows.Add(new[] { "Type", d.Hdd ? "HDD" : "SSD" });
                rows.Add(new[] { "Read / write", U.Bytes(d.R) + "/s / " + U.Bytes(d.W) + "/s" });
                if (d.Active >= 0) rows.Add(new[] { "Active time", d.Active.ToString("0") + "%" });
                if (d.Temp > 0) rows.Add(new[] { "Temperature", U.Celsius(d.Temp) });
            }
            if (volumes.Count > 0)
            {
                rows.Add(new[] { "Other volumes", null });
                rows.AddRange(volumes);
            }
        }
    }

    class NetModule : Module
    {
        static readonly Color Up = Color.FromArgb(255, 90, 82), Down = Color.FromArgb(76, 154, 255);
        Dictionary<string, long[]> prev = new Dictionary<string, long[]>();
        double up, down, totalUp, totalDown;
        string iface = "-", ip = "-";

        public NetModule()
        {
            Name = "Network"; Label = "NET"; Color = Down; HistoryMax = 0;
        }

        public override void Update(double dt)
        {
            long dUp = 0, dDown = 0;
            Dictionary<string, long[]> cur = new Dictionary<string, long[]>();
            string name = "-", addr = "-";
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = n.GetIPProperties();
                    if (props.GatewayAddresses.Count == 0) continue;   // only adapters that actually route traffic
                    IPv4InterfaceStatistics st = n.GetIPv4Statistics();
                    long[] now = { st.BytesSent, st.BytesReceived };
                    cur[n.Id] = now;
                    long[] old;
                    if (prev.TryGetValue(n.Id, out old))
                    {
                        dUp += Math.Max(0, now[0] - old[0]);
                        dDown += Math.Max(0, now[1] - old[1]);
                    }
                    if (name == "-")
                    {
                        name = n.Name;
                        foreach (UnicastIPAddressInformation a in props.UnicastAddresses)
                            if (a.Address.AddressFamily == AddressFamily.InterNetwork) { addr = a.Address.ToString(); break; }
                    }
                }
                catch { }
            }
            prev = cur; iface = name; ip = addr;
            totalUp += dUp; totalDown += dDown;
            up = dt > 0 ? dUp / dt : 0;
            down = dt > 0 ? dDown / dt : 0;
            Busy = up + down >= 1024 * 1024;
            BigText = U.Bytes(down) + "/s";
            Tooltip = "Network  ↓ " + U.Bytes(down) + "/s  ↑ " + U.Bytes(up) + "/s";
            Push((float)(down + up));
        }

        public override void DrawIcon(Graphics g, int s, Color fg, WidgetStyle style)
        {
            if (style == WidgetStyle.LineChart) { base.DrawIcon(g, s, fg, style); return; }
            float row = s / 2f;
            DrawSpeed(g, 0, s, U.Short(up), Draw.TrayAccent(Up, fg), true);
            DrawSpeed(g, row, s, U.Short(down), Draw.TrayAccent(Down, fg), false);
        }

        static void DrawSpeed(Graphics g, float y, int size, string speed, Color color, bool upload)
        {
            float rowHeight = size / 2f;
            float width = (float)Math.Round(size * 3 / 16f), height = (float)Math.Round(size * 5 / 16f);
            float stemWidth = Draw.TrayStrokeWidth(size);
            float stemX = (float)Math.Floor((width - stemWidth) / 2);
            float stemHeight = (float)Math.Round(height * 0.4f);
            float top = (float)Math.Floor(y + (rowHeight - height) / 2);
            float bottom = top + height;
            float tip = upload ? top : bottom;
            float shoulder = upload ? bottom - stemHeight : top + stemHeight;
            using (SolidBrush b = new SolidBrush(color))
            {
                g.FillPolygon(b, new[] { new PointF(width / 2, tip), new PointF(0, shoulder), new PointF(width, shoulder) });
                g.FillRectangle(b, stemX, upload ? shoulder : top, stemWidth, stemHeight);
            }
            float textLeft = width + Math.Max(1, size / 16);
            Draw.Fit(g, speed, new RectangleF(textLeft, y, size - textLeft, rowHeight), color, true);
        }

        public override void Details(List<string[]> rows)
        {
            rows.Add(new[] { "Download", U.Bytes(down) + "/s" });
            rows.Add(new[] { "Upload", U.Bytes(up) + "/s" });
            rows.Add(new[] { "Interface", iface });
            rows.Add(new[] { "Local IP", ip });
            rows.Add(new[] { "Since start", null });
            rows.Add(new[] { "Downloaded", U.Bytes(totalDown) });
            rows.Add(new[] { "Uploaded", U.Bytes(totalUp) });
        }
    }

    class BatteryModule : Module
    {
        PowerStatus ps = SystemInformation.PowerStatus;

        public BatteryModule()
        {
            Name = "Battery"; Label = "BAT"; Color = Color.FromArgb(52, 199, 89);
        }

        public override bool Available { get { return (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0; } }

        bool Plugged { get { return ps.PowerLineStatus == PowerLineStatus.Online; } }

        // From the battery driver (first battery only); 0 / int.MinValue where it does not say.
        string path;
        bool relative;                       // capacities in relative units instead of mWh
        int rateMw = int.MinValue, voltageMv;
        long capacity, full, design;
        int cycles;

        static string FindBattery()
        {
            Guid cls = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");   // GUID_DEVCLASS_BATTERY
            IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, 0x12);   // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            if (set == new IntPtr(-1)) return null;
            try
            {
                Native.SP_DEVICE_INTERFACE_DATA data = new Native.SP_DEVICE_INTERFACE_DATA();
                data.cbSize = Marshal.SizeOf(data);
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cls, 0, ref data)) return null;
                int size;
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out size, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA
                    if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out size, IntPtr.Zero)) return null;
                    return Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
        }

        void ReadDriver()
        {
            if (path == null) path = FindBattery() ?? "";
            if (path.Length == 0) return;
            IntPtr h = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h == new IntPtr(-1)) return;
            try
            {
                byte[] tag = new byte[4], none = new byte[4];
                int ret;
                if (!Native.DeviceIoControl(h, 0x294040, none, 4, tag, 4, out ret, IntPtr.Zero)) return;   // IOCTL_BATTERY_QUERY_TAG
                // BATTERY_QUERY_INFORMATION { tag, BatteryInformation, 0 } -> BATTERY_INFORMATION
                byte[] q = new byte[12], info = new byte[36];
                Array.Copy(tag, q, 4);
                if (Native.DeviceIoControl(h, 0x294044, q, q.Length, info, info.Length, out ret, IntPtr.Zero))
                {
                    relative = (BitConverter.ToUInt32(info, 0) & 0x40000000) != 0;
                    design = BitConverter.ToUInt32(info, 12);
                    full = BitConverter.ToUInt32(info, 16);
                    cycles = (int)BitConverter.ToUInt32(info, 32);
                }
                // BATTERY_WAIT_STATUS { tag, timeout, ... } -> BATTERY_STATUS { state, capacity, voltage, rate }
                byte[] w = new byte[20], st = new byte[16];
                Array.Copy(tag, w, 4);
                if (Native.DeviceIoControl(h, 0x29404C, w, w.Length, st, st.Length, out ret, IntPtr.Zero))
                {
                    capacity = BitConverter.ToUInt32(st, 4);
                    voltageMv = (int)BitConverter.ToUInt32(st, 8);
                    rateMw = BitConverter.ToInt32(st, 12);   // negative while discharging; 0x80000000 = unknown
                }
            }
            catch { }
            finally { Native.CloseHandle(h); }
        }

        static string Wh(long mwh) { return (mwh / 1000.0).ToString("0.0") + " Wh"; }

        string Rate
        {
            get
            {
                if (rateMw == int.MinValue || rateMw == 0 || relative) return null;
                return (rateMw > 0 ? "+" : "−") + (Math.Abs(rateMw) / 1000.0).ToString("0.0") + " W";
            }
        }

        // Energy saver, power mode on battery and apps that keep the discrete GPU awake, read every 10 s.
        PowerInfo power;
        DateTime powerRead = DateTime.MinValue;
        List<KeyValuePair<string, string>> everyday = new List<KeyValuePair<string, string>>();

        List<string[]> Hints()
        {
            List<string[]> h = power != null ? power.BatteryHints() : new List<string[]>();
            if (!Plugged && everyday.Count > 0)
                h.Add(new[] { GpuPrefs.Hint(everyday), "Let Windows decide for " + (everyday.Count == 1 ? "this app" : "these apps"), "gpureset" });
            return h;
        }

        public override void Update(double dt)
        {
            ReadDriver();
            if ((DateTime.UtcNow - powerRead).TotalSeconds >= 10)
            {
                powerRead = DateTime.UtcNow;
                try { power = PowerInfo.Read(); } catch { power = null; }
                everyday = GpuModule.Hybrid ? GpuPrefs.EverydayOnHighPerformance() : new List<KeyValuePair<string, string>>();
            }
            Value = U.Clamp01(ps.BatteryLifePercent);
            int pct = (int)Math.Round(Value * 100);
            Color = Plugged ? Color.FromArgb(52, 199, 89) : (pct <= 20 ? Color.FromArgb(255, 90, 82) : Color.FromArgb(255, 204, 0));
            IconText = pct.ToString(); IconUnit = "%"; BigText = pct + "%";
            Tooltip = "Battery " + pct + "%" + (Rate != null ? ", " + Rate : "") + (Plugged ? " (plugged in)" : "")
                + (Hints().Count > 0 ? "\n☝ Battery hint" : "");
            Push(pct);
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            Outline(g, p, r, 0.05f, 0.20f, 0.76f, 0.60f);
            g.FillRectangle(b, Box(r, null, 0.81f, 0.36f, 0.16f, 0.28f));
            if (Plugged)
            {
                PointF[] bolt = {
                    new PointF(0.49f, 0.28f), new PointF(0.25f, 0.55f), new PointF(0.42f, 0.55f),
                    new PointF(0.36f, 0.72f), new PointF(0.62f, 0.44f), new PointF(0.45f, 0.44f)
                };
                for (int i = 0; i < bolt.Length; i++)
                    bolt[i] = new PointF(r.X + bolt[i].X * r.Width, r.Y + bolt[i].Y * r.Height);
                g.FillPolygon(b, bolt);
            }
        }

        public override void Details(List<string[]> rows)
        {
            bool charging = (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
            rows.Add(new[] { "Level", BigText });
            rows.Add(new[] { "Power source", Plugged ? "AC adapter" : "Battery" });
            rows.Add(new[] { "State", charging ? "Charging" : (Plugged ? "Not charging" : "Discharging") });
            if (!Plugged && ps.BatteryLifeRemaining > 0) rows.Add(new[] { "Time remaining", U.Duration(ps.BatteryLifeRemaining) });
            if (Rate != null) rows.Add(new[] { rateMw > 0 ? "Into battery" : "Power draw", Rate.Substring(1) });
            if (!relative && full > 0 && capacity > 0) rows.Add(new[] { "Energy", Wh(capacity) + " of " + Wh(full) });
            if (!relative && design > 0 && full > 0)
                rows.Add(new[] { "Health", Math.Round(100.0 * full / design) + "% of " + Wh(design) });
            if (voltageMv > 0) rows.Add(new[] { "Voltage", (voltageMv / 1000.0).ToString("0.0") + " V" });
            if (cycles > 0) rows.Add(new[] { "Cycle count", cycles.ToString() });
            PowerInfo pw = power;
            if (pw != null)
            {
                rows.Add(new[] { "Power", null });
                if (pw.SaverText != null) rows.Add(new[] { "Energy saver", pw.SaverText });
                if (pw.ModeDc != null) rows.Add(new[] { "Power mode on battery", pw.ModeDc });
            }
            foreach (string[] h in Hints())
            {
                rows.Add(new[] { Hint, h[0] });
                rows.Add(new[] { Link, h[1], h[2] });
            }
        }

        public override void Action(string id)
        {
            if (id == "gpureset") GpuPrefs.Reset();
            else if (power != null) power.Apply(id);
            try { power = PowerInfo.Read(); } catch { }
            everyday = GpuModule.Hybrid ? GpuPrefs.EverydayOnHighPerformance() : new List<KeyValuePair<string, string>>();
            powerRead = DateTime.UtcNow;
        }
    }

    // Battery levels of connected Bluetooth devices (headsets, earbuds) as Windows reports them.
    class BluetoothModule : Module
    {
        class Device
        {
            public string Name;
            public int Level = -1;      // percent
            public bool Connected;
        }

        static Native.DEVPROPKEY batteryKey = new Native.DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static Native.DEVPROPKEY nameKey = new Native.DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);   // FriendlyName
        static readonly Regex AddressPattern = new Regex(@"[&_]([0-9A-F]{12})(_|\\|$)", RegexOptions.IgnoreCase);

        List<Device> devices = new List<Device>();
        DateTime scanned = DateTime.MinValue;

        public BluetoothModule()
        {
            Name = "Bluetooth"; Label = "BT"; Color = Color.FromArgb(10, 132, 255);
            Scan();
        }

        // Shown only when at least one paired device has ever reported a battery level.
        public override bool Available { get { return devices.Count > 0; } }

        // Every paired device that has a battery level, one entry per Bluetooth address.
        void Scan()
        {
            Dictionary<ulong, Device> found = new Dictionary<ulong, Device>();
            IntPtr set = Native.SetupDiGetAllDevices(IntPtr.Zero, null, IntPtr.Zero, 0x6);   // DIGCF_PRESENT | DIGCF_ALLCLASSES
            if (set == new IntPtr(-1)) return;
            try
            {
                Native.SP_DEVINFO_DATA data = new Native.SP_DEVINFO_DATA();
                data.cbSize = Marshal.SizeOf(data);
                StringBuilder id = new StringBuilder(512);
                byte[] buf = new byte[512];
                for (int i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref data); i++)
                {
                    int req;
                    uint type;
                    if (!Native.SetupDiGetDeviceInstanceId(set, ref data, id, id.Capacity, out req)) continue;
                    string inst = id.ToString();
                    if (!inst.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Native.SetupDiGetDevicePropertyW(set, ref data, ref batteryKey, out type, buf, buf.Length, out req, 0) || req < 1) continue;
                    int level = buf[0];
                    Match m = AddressPattern.Match(inst);
                    if (!m.Success || level > 100) continue;
                    ulong addr = Convert.ToUInt64(m.Groups[1].Value, 16);
                    string name = "";
                    if (Native.SetupDiGetDevicePropertyW(set, ref data, ref nameKey, out type, buf, buf.Length, out req, 0) && req > 2)
                        name = Encoding.Unicode.GetString(buf, 0, req - 2);
                    if (!found.ContainsKey(addr))
                    {
                        Device d = new Device();
                        d.Name = Regex.Replace(name, @"\s+(Hands-Free( AG)?|Stereo|Avrcp.*)$", "", RegexOptions.IgnoreCase).Trim();
                        d.Level = level;
                        d.Connected = true;   // assumed for devices the classic Bluetooth API does not list (Bluetooth LE)
                        found[addr] = d;
                    }
                }
            }
            catch { }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }

            // The battery property keeps its last value after a device disconnects, so ask the Bluetooth stack who is connected.
            try
            {
                Native.BLUETOOTH_DEVICE_SEARCH_PARAMS p = new Native.BLUETOOTH_DEVICE_SEARCH_PARAMS();
                p.dwSize = Marshal.SizeOf(p);
                p.fReturnAuthenticated = p.fReturnRemembered = p.fReturnConnected = 1;
                Native.BLUETOOTH_DEVICE_INFO info = new Native.BLUETOOTH_DEVICE_INFO();
                info.dwSize = Marshal.SizeOf(info);
                IntPtr find = Native.BluetoothFindFirstDevice(ref p, ref info);
                if (find != IntPtr.Zero)
                {
                    do
                    {
                        Device d;
                        if (found.TryGetValue(info.Address, out d))
                        {
                            d.Connected = info.fConnected != 0;
                            if (!string.IsNullOrEmpty(info.szName)) d.Name = info.szName;
                        }
                        info.dwSize = Marshal.SizeOf(info);
                    } while (Native.BluetoothFindNextDevice(find, ref info));
                    Native.BluetoothFindDeviceClose(find);
                }
            }
            catch { }   // no Bluetooth radio

            devices = found.Values.OrderBy(d => d.Name).ToList();
            scanned = DateTime.UtcNow;
        }

        public override void Update(double dt)
        {
            if ((DateTime.UtcNow - scanned).TotalSeconds >= 10) Scan();   // levels change slowly; a scan walks all devices
            List<Device> on = devices.Where(d => d.Connected).ToList();
            if (on.Count == 0)
            {
                Value = 0; IconText = "–"; IconUnit = ""; BigText = "–";
                Tooltip = "Bluetooth: no device connected";
                Push(0);
                return;
            }
            // The icon shows the emptiest connected device.
            Device low = on.OrderBy(d => d.Level).First();
            Value = low.Level / 100f;
            IconText = low.Level.ToString(); IconUnit = "%"; BigText = low.Level + "%";
            Tooltip = "Bluetooth: " + string.Join(", ", on.Select(d => d.Name + " " + d.Level + "%"));
            Push(low.Level);
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            // The Bluetooth rune.
            PointF[] rune = {
                new PointF(0.28f, 0.30f), new PointF(0.72f, 0.70f), new PointF(0.50f, 0.90f), new PointF(0.50f, 0.10f),
                new PointF(0.72f, 0.30f), new PointF(0.28f, 0.70f)
            };
            for (int i = 0; i < rune.Length; i++) rune[i] = new PointF(r.X + rune[i].X * r.Width, r.Y + rune[i].Y * r.Height);
            using (Pen q = (Pen)p.Clone())
            {
                q.LineJoin = LineJoin.Round; q.StartCap = q.EndCap = LineCap.Round;
                g.DrawLines(q, rune);
            }
        }

        public override void Details(List<string[]> rows)
        {
            foreach (Device d in devices)
                rows.Add(new[] { d.Name, d.Connected ? d.Level + "%" : "Not connected" });
        }
    }

    // Switches the input source of external monitors (VCP feature 0x60 over DDC/CI).
    class DisplayModule : Module
    {
        const byte InputSelect = 0x60;

        class Mon
        {
            public IntPtr H;
            public string Name;
            public int Current;
            public List<int> Inputs = new List<int>();
        }

        List<Mon> mons = new List<Mon>();
        Dictionary<string, string> capsCache = new Dictionary<string, string>();
        volatile bool scanning, scanned;
        ContextMenuStrip menu = new ContextMenuStrip();

        // Input values from the VESA MCCS standard. Some monitors use their own codes (often for USB-C).
        static string InputName(int v)
        {
            switch (v)
            {
                case 0x01: return "VGA 1";
                case 0x02: return "VGA 2";
                case 0x03: return "DVI 1";
                case 0x04: return "DVI 2";
                case 0x05: return "Composite 1";
                case 0x06: return "Composite 2";
                case 0x07: return "S-Video 1";
                case 0x08: return "S-Video 2";
                case 0x09: return "Tuner 1";
                case 0x0A: return "Tuner 2";
                case 0x0B: return "Tuner 3";
                case 0x0C: return "Component 1";
                case 0x0D: return "Component 2";
                case 0x0E: return "Component 3";
                case 0x0F: return "DisplayPort 1";
                case 0x10: return "DisplayPort 2";
                case 0x11: return "HDMI 1";
                case 0x12: return "HDMI 2";
                default: return "Input 0x" + v.ToString("X2");
            }
        }

        static string InputShort(int v)
        {
            switch (v)
            {
                case 0x01: case 0x02: return "VG" + v;
                case 0x03: case 0x04: return "DV" + (v - 2);
                case 0x0F: case 0x10: return "DP" + (v - 0x0E);
                case 0x11: case 0x12: return "HD" + (v - 0x10);
                default: return v.ToString("X2");
            }
        }

        public DisplayModule()
        {
            Name = "Display"; Label = "MON"; Color = Color.FromArgb(90, 200, 250); IconText = "…";
            Scan(false);
            SystemEvents.DisplaySettingsChanged += delegate { Scan(false); };
        }

        void Scan(bool forgetCapabilities)
        {
            if (scanning) return;
            scanning = true;
            Thread t = new Thread(delegate()
            {
                try { ScanNow(forgetCapabilities); } catch { } finally { scanning = false; scanned = true; }
            });
            t.IsBackground = true;
            t.Start();
        }

        static string ReadCaps(IntPtr h)
        {
            for (int attempt = 0; attempt < 2; attempt++)   // DDC/CI replies get lost now and then
            {
                uint len;
                if (!Native.GetCapabilitiesStringLength(h, out len) || len == 0) continue;
                StringBuilder sb = new StringBuilder((int)len + 1);
                if (Native.CapabilitiesRequestAndCapabilitiesReply(h, sb, len)) return sb.ToString();
            }
            return "";
        }

        // Finds every monitor that answers the input-select query. Slow (seconds), so never on the UI thread.
        public void ScanNow(bool forgetCapabilities)
        {
            if (forgetCapabilities) capsCache.Clear();
            List<IntPtr> hmons = new List<IntPtr>();
            Native.MonitorEnumProc cb = delegate(IntPtr hm, IntPtr dc, IntPtr rc, IntPtr d) { hmons.Add(hm); return true; };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);

            List<Mon> found = new List<Mon>();
            for (int i = 0; i < hmons.Count; i++)
            {
                uint n;
                if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hmons[i], out n) || n == 0) continue;
                Native.PHYSICAL_MONITOR[] arr = new Native.PHYSICAL_MONITOR[n];
                if (!Native.GetPhysicalMonitorsFromHMONITOR(hmons[i], n, arr)) continue;
                for (int j = 0; j < arr.Length; j++)
                {
                    IntPtr h = arr[j].hPhysicalMonitor;
                    uint cur, max;
                    if (!Native.GetVCPFeatureAndVCPFeatureReply(h, InputSelect, IntPtr.Zero, out cur, out max))
                    {
                        Native.DestroyPhysicalMonitor(h);   // laptop panels and some docks do not speak DDC/CI
                        continue;
                    }
                    Mon m = new Mon();
                    m.H = h; m.Current = (int)(cur & 0xFF); m.Name = arr[j].szPhysicalMonitorDescription;

                    string key = i + "|" + j + "|" + m.Name, caps;
                    if (!capsCache.TryGetValue(key, out caps))
                    {
                        caps = ReadCaps(h);
                        if (caps.Length > 0) capsCache[key] = caps;
                    }
                    Match model = Regex.Match(caps, @"model\(([^)]+)\)");
                    if (model.Success) m.Name = model.Groups[1].Value.Trim();
                    Match inputs = Regex.Match(caps, @"(?<![0-9A-Fa-f])60\s*\(([0-9A-Fa-f\s]+)\)");
                    if (inputs.Success)
                    {
                        foreach (string s in inputs.Groups[1].Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            int v;
                            if (int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out v) && !m.Inputs.Contains(v)) m.Inputs.Add(v);
                        }
                    }
                    if (m.Inputs.Count == 0) m.Inputs.AddRange(new[] { 0x0F, 0x10, 0x11, 0x12 });   // monitor did not say; offer the usual ones
                    if (!m.Inputs.Contains(m.Current)) m.Inputs.Add(m.Current);
                    found.Add(m);
                }
            }
            List<Mon> old;
            lock (App.Sync) { old = mons; mons = found; }
            foreach (Mon m in old) Native.DestroyPhysicalMonitor(m.H);
        }

        public string Describe()
        {
            StringBuilder sb = new StringBuilder();
            foreach (Mon m in mons)
                sb.AppendLine(m.Name + ": current " + InputName(m.Current) + "; available " + string.Join(", ", m.Inputs.Select(x => InputName(x)).ToArray()));
            return sb.Length == 0 ? "No monitor with DDC/CI input control found." : sb.ToString();
        }

        public override void Update(double dt)
        {
            if (mons.Count == 0)
            {
                IconText = scanned ? "–" : "…";
                Tooltip = scanned ? "Display: no monitor with input control (DDC/CI)" : "Display: looking for monitors…";
            }
            else
            {
                IconText = InputShort(mons[0].Current);
                Tooltip = "Display: " + string.Join(", ", mons.Select(m => m.Name + " on " + InputName(m.Current)).ToArray());
            }
            BigText = IconText;
        }

        public override ContextMenuStrip ClickMenu()
        {
            List<Mon> list;
            lock (App.Sync) list = mons;
            menu.Items.Clear();
            if (list.Count == 0)
            {
                menu.Items.Add(scanning ? "Looking for monitors…" : "No monitor with input control (DDC/CI) found").Enabled = false;
            }
            foreach (Mon m in list)
            {
                Mon mon = m;
                uint cur, max;
                if (Native.GetVCPFeatureAndVCPFeatureReply(mon.H, InputSelect, IntPtr.Zero, out cur, out max)) mon.Current = (int)(cur & 0xFF);
                menu.Items.Add(mon.Name).Enabled = false;
                foreach (int input in mon.Inputs)
                {
                    int value = input;
                    ToolStripMenuItem it = new ToolStripMenuItem(InputName(value));
                    it.Checked = value == mon.Current;
                    it.Click += delegate
                    {
                        if (value == mon.Current) return;
                        Thread t = new Thread(delegate()
                        {
                            if (Native.SetVCPFeature(mon.H, InputSelect, (uint)value)) mon.Current = value;
                        });
                        t.IsBackground = true;
                        t.Start();
                    };
                    menu.Items.Add(it);
                }
                menu.Items.Add(new ToolStripSeparator());
            }
            menu.Items.Add("Rescan monitors", null, delegate { Scan(true); });
            return menu;
        }

        protected internal override void DrawSymbol(Graphics g, RectangleF r, Pen p, Brush b)
        {
            // Monitor on a stand.
            Outline(g, p, r, 0.04f, 0.09f, 0.92f, 0.64f);
            Line(g, p, r, 0.5f, 0.73f, 0.5f, 0.9f);
            Line(g, p, r, 0.25f, 0.9f, 0.75f, 0.9f);
        }

        public override void DrawIcon(Graphics g, int s, Color fg, WidgetStyle style)
        {
            if (style == WidgetStyle.Mini || style == WidgetStyle.SymbolWithValue) { base.DrawIcon(g, s, fg, style); return; }
            // No level to chart: a monitor with the active input written on its screen.
            PaintSymbol(g, new RectangleF(0, 0, s, s), s, fg);
            DrawValue(g, new RectangleF(s * 0.12f, s * 0.15f, s * 0.76f, s * 0.52f), fg);
        }

        public override void Details(List<string[]> rows)
        {
            foreach (Mon m in mons) rows.Add(new[] { m.Name, InputName(m.Current) });
        }
    }

    class Popup : Form
    {
        public Module M;
        public DateTime HiddenAt;
        public float S = 1;
        List<string[]> rows = new List<string[]>();
        Point anchor;

        public Popup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            AutoScaleMode = AutoScaleMode.None;
            int round = 2;
            try { Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
            Deactivate += delegate { HiddenAt = DateTime.UtcNow; Hide(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Hide(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;         // WS_EX_TOOLWINDOW: keep out of Alt+Tab
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                return cp;
            }
        }

        public int W { get { return (int)(300 * S); } }

        public int SetModule(Module m)
        {
            M = m;
            S = App.Dpi / 96f;
            rows = new List<string[]>();
            m.Details(rows);
            float h = 14 + 36 + 64 + (m.Bars != null ? 36 : 0) + 10;
            using (Bitmap bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            using (Font norm = NormFont())
            {
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                foreach (string[] r in rows)
                {
                    if (r[0] == Module.Note || r[0] == Module.Hint) h += TextHeight(g, norm, r) / S;
                    else h += r[1] == null ? 26 : 20;
                }
            }
            return (int)(h * S);
        }

        Font NormFont() { return new Font("Segoe UI", 9 * S * 96f / 72f, FontStyle.Regular, GraphicsUnit.Pixel); }

        // Notes and hints wrap; hints leave room on the left for the hand.
        float TextLeft(string[] r) { return r[0] == Module.Hint ? 22 * S : 0; }

        float TextHeight(Graphics g, Font f, string[] r)
        {
            float cw = W - 28 * S - TextLeft(r);
            return (float)Math.Ceiling(g.MeasureString(r[1], f, (int)cw).Height) + 6 * S;
        }

        List<KeyValuePair<RectangleF, string>> links = new List<KeyValuePair<RectangleF, string>>();

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = links.Any(l => l.Key.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            foreach (KeyValuePair<RectangleF, string> l in links.ToArray())
            {
                if (!l.Key.Contains(e.Location)) continue;
                lock (App.Sync) { try { M.Action(l.Value); } catch { } }
                if (Visible) RefreshData();
                return;
            }
        }

        public void ShowFor(Module m, Point at)
        {
            anchor = at;
            Place(SetModule(m));
            Show();
            Activate();
            Native.SetForegroundWindow(Handle);
            Invalidate();
        }

        public void RefreshData()
        {
            int h = SetModule(M);
            if (h != Height) Place(h);
            Invalidate();
        }

        void Place(int h)
        {
            Rectangle wa = Screen.FromPoint(anchor).WorkingArea;
            int m = (int)(8 * S);
            int x = Math.Max(wa.Left + m, Math.Min(anchor.X - W / 2, wa.Right - W - m));
            int y = anchor.Y - h - 2 * m;
            if (y < wa.Top + m) y = Math.Max(wa.Top + m, anchor.Y + 2 * m);
            y = Math.Max(wa.Top + m, Math.Min(y, wa.Bottom - h - m));
            Bounds = new Rectangle(x, y, W, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (M != null) lock (App.Sync) PaintTo(e.Graphics, ClientSize.Width, ClientSize.Height);
        }

        public void PaintTo(Graphics g, int w, int h)
        {
            bool light = U.Light("AppsUseLightTheme");
            Color bg = light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(32, 32, 32);
            Color fg = light ? Color.FromArgb(20, 20, 20) : Color.FromArgb(240, 240, 240);
            Color dim = light ? Color.FromArgb(105, 105, 105) : Color.FromArgb(155, 155, 155);
            Color panel = light ? Color.FromArgb(234, 234, 234) : Color.FromArgb(46, 46, 46);
            g.Clear(bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float p = 14 * S, y = p, cw = w - 2 * p;

            float pt = S * 96f / 72f;   // point sizes in pixels at the taskbar's DPI
            using (Font title = new Font("Segoe UI", 11 * pt, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font big = new Font("Segoe UI", 15 * pt, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font norm = new Font("Segoe UI", 9 * pt, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font hdr = new Font("Segoe UI", 7.5f * pt, FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush bFg = new SolidBrush(fg), bDim = new SolidBrush(dim), bPanel = new SolidBrush(panel), bCol = new SolidBrush(M.Color))
            using (StringFormat near = new StringFormat(StringFormatFlags.NoWrap), far = new StringFormat(StringFormatFlags.NoWrap))
            {
                near.Trimming = far.Trimming = StringTrimming.EllipsisCharacter;
                near.LineAlignment = far.LineAlignment = StringAlignment.Center;
                far.Alignment = StringAlignment.Far;

                RectangleF head = new RectangleF(p, y, cw, 30 * S);
                g.DrawString(M.Name, title, bFg, head, near);
                g.DrawString(M.BigText, big, bCol, head, far);
                y += 36 * S;

                RectangleF cr = new RectangleF(p, y, cw, 56 * S);
                g.FillRectangle(bPanel, cr);
                Draw.Chart(g, cr, M.History, M.HistoryMax, M.Color, 60);
                y += 64 * S;

                if (M.Bars != null)
                {
                    int n = M.Bars.Length;
                    float bw = cw / n, bh = 28 * S, gap = bw > 4 ? 1.5f * S : 0;
                    for (int i = 0; i < n; i++)
                    {
                        float v = bh * U.Clamp01(M.Bars[i]);
                        g.FillRectangle(bPanel, p + i * bw, y, bw - gap, bh);
                        g.FillRectangle(bCol, p + i * bw, y + bh - v, bw - gap, v);
                    }
                    y += 36 * S;
                }

                links.Clear();
                Color hand = light ? Color.FromArgb(196, 120, 0) : Color.FromArgb(255, 185, 40);
                foreach (string[] r in rows)
                {
                    if (r[0] == Module.Note || r[0] == Module.Hint)
                    {
                        float th = TextHeight(g, norm, r), left = TextLeft(r);
                        RectangleF tr = new RectangleF(p + left, y + 3 * S, cw - left, th);
                        if (r[0] == Module.Hint)
                        {
                            using (Font sym = new Font("Segoe UI Symbol", 11 * pt, FontStyle.Regular, GraphicsUnit.Pixel))
                            using (SolidBrush bHand = new SolidBrush(hand))
                                g.DrawString("☝", sym, bHand, p - 2 * S, y);
                        }
                        g.DrawString(r[1], norm, r[0] == Module.Hint ? bFg : bDim, tr);
                        y += th;
                    }
                    else if (r[0] == Module.Link)
                    {
                        float left = 22 * S;
                        SizeF sz = g.MeasureString(r[1], norm);
                        RectangleF lr = new RectangleF(p + left, y, Math.Min(sz.Width, cw - left), 20 * S);
                        using (Font ul = new Font(norm, FontStyle.Underline))
                            g.DrawString(r[1], ul, bCol, lr, near);
                        if (r.Length > 2 && r[2] != null) links.Add(new KeyValuePair<RectangleF, string>(lr, r[2]));
                        y += 20 * S;
                    }
                    else if (r[1] == null)
                    {
                        g.DrawString(r[0].ToUpper(), hdr, bDim, new RectangleF(p, y + 6 * S, cw, 20 * S), near);
                        y += 26 * S;
                    }
                    else
                    {
                        RectangleF rr = new RectangleF(p, y, cw, 20 * S);
                        g.DrawString(r[0], norm, r[1].Length == 0 ? bFg : bDim, rr, near);
                        g.DrawString(r[1], norm, bFg, rr, far);
                        y += 20 * S;
                    }
                }
            }
            using (Pen border = new Pen(Color.FromArgb(light ? 200 : 70, light ? 200 : 70, light ? 200 : 70)))
                g.DrawRectangle(border, 0, 0, w - 1, h - 1);
        }
    }

    // Horizontal space on the taskbar between the app buttons and the tray, and left of Start, read through UI Automation
    // on a background thread (the taskbar's own window rectangles do not follow the Windows 11 buttons).
    static class TaskbarGap
    {
        static volatile int[] limits;   // { left, right } next to the tray and { left, right } left of Start, in screen pixels
        static volatile bool active;
        static volatile int misses;
        static Thread thread;

        public static int[] Limits { get { return limits; } }
        public static bool Failed { get { return misses >= 5; } }   // no readable horizontal taskbar for a while

        public static bool Active
        {
            set
            {
                active = value;
                if (!value || thread != null) return;
                thread = new Thread(Loop);
                thread.IsBackground = true;
                thread.Start();
            }
        }

        static void Loop()
        {
            while (true)
            {
                if (active)
                {
                    int[] now = null;
                    try { now = Measure(); } catch { }
                    if (now != null) { limits = now; misses = 0; }
                    else if (misses < 5) misses++;
                    else limits = null;
                }
                Thread.Sleep(1000);
            }
        }

        static int[] Measure()
        {
            IntPtr h = Native.FindWindow("Shell_TrayWnd", null);
            Native.RECT bar;
            if (h == IntPtr.Zero || !Native.GetWindowRect(h, out bar) || bar.Right - bar.Left < bar.Bottom - bar.Top) return null;

            // The classic tray window: the fallback where the tray buttons have other names (Windows 10, older
            // Windows 11 builds, taskbar replacements). Windows 11 keeps it, but not always where the tray is.
            IntPtr notify = Native.FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
            Native.RECT nr;
            int classic = -1;
            if (notify != IntPtr.Zero && Native.IsWindowVisible(notify) && Native.GetWindowRect(notify, out nr) && nr.Right > nr.Left
                && nr.Left > bar.Left && nr.Left < bar.Right) classic = nr.Left;

            AutomationElement root = AutomationElement.FromHandle(h);
            CacheRequest cache = new CacheRequest();
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.ClassNameProperty);
            cache.AutomationElementMode = AutomationElementMode.None;
            List<System.Windows.Rect> others = new List<System.Windows.Rect>();
            int right = bar.Right, widgetsLeft = -1, widgetsRight = bar.Left;
            bool tray = false;
            using (cache.Activate())
                foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                {
                    System.Windows.Rect r = e.Cached.BoundingRectangle;
                    string cls = e.Cached.ClassName ?? "", id = e.Cached.AutomationId ?? "";
                    if (r.IsEmpty || r.Width < 1) continue;
                    if (cls.StartsWith("SystemTray.")) { right = Math.Min(right, (int)r.Left); tray = true; }
                    else if (id == "WidgetsButton") { widgetsLeft = (int)r.Left; widgetsRight = (int)r.Right; }
                    else others.Add(r);
                }
            if (!tray && classic >= 0) right = classic;
            if (!tray && classic < 0) return null;
            // Only buttons left of the tray are app buttons; those inside it (clock, chevron, show desktop) are not.
            int left = bar.Left, first = right;
            foreach (System.Windows.Rect r in others)
                if (r.Left + r.Width / 2 < right) { left = Math.Max(left, (int)r.Right); first = Math.Min(first, (int)r.Left); }
            int farLeft = bar.Left;
            if (widgetsLeft >= left && widgetsLeft > (bar.Left + bar.Right) / 2) right = Math.Min(right, widgetsLeft);   // sits next to the tray
            else { left = Math.Max(left, widgetsRight); farLeft = widgetsRight; }
            // The second space: left of Start on a centered taskbar (empty on a left-aligned one).
            return new[] { left, right, farLeft, Math.Max(farLeft, first) };
        }
    }

    // Draws the module icons larger than the 16 px (at 100 %) Windows gives every tray icon:
    // a transparent window over a free part of the taskbar: left of Start, or else left of the tray.
    class TaskbarStrip : Form
    {
        public Func<List<Module>> Modules;
        public Func<Module, int, Bitmap> RenderIcon;
        public Action<Module> LeftClick, RightClick;
        public int IconUnits;            // icon size in 100 % pixels; 0 = off
        const int Gap = 8;               // between two icons, in 100 % pixels
        List<Module> shown = new List<Module>();
        int slot = 1;
        Module hover;
        int[] drawnGap;
        Native.RECT drawnBar;
        ToolTip tip = new ToolTip();
        System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        public TaskbarStrip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            tip.ShowAlways = true;       // the strip never becomes the active window
            timer.Interval = 200;
            timer.Tick += delegate { KeepPlace(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x8000000 | 0x80 | 0x8;   // LAYERED, NOACTIVATE, TOOLWINDOW, TOPMOST
                return cp;
            }
        }

        // The strip stands in for the tray icons, unless the taskbar cannot be read or has no room for them.
        public bool Replaces { get { return IconUnits > 0 && !TaskbarGap.Failed && fits; } }
        bool fits = true;
        public Action Changed;   // Replaces changed outside a refresh

        public void SetSize(int units)
        {
            IconUnits = units;
            TaskbarGap.Active = units > 0;
            timer.Enabled = units > 0;
            if (units == 0 && Visible) Hide();
        }

        // False while there is nothing to sit on: no taskbar, an auto-hidden one, or a full-screen app in front.
        static bool Bar(out IntPtr h, out Native.RECT bar)
        {
            bar = new Native.RECT();
            h = Native.FindWindow("Shell_TrayWnd", null);
            if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out bar)) return false;
            int height = bar.Bottom - bar.Top;
            Rectangle screen = Screen.FromHandle(h).Bounds;
            if (Math.Min(bar.Bottom, screen.Bottom) - Math.Max(bar.Top, screen.Top) <= height / 2) return false;
            // Any opaque window above the taskbar that fills the screen. The taskbar's topmost flag is no help: Windows
            // also clears it for transparent full-screen overlays, which are layered windows and skipped here.
            for (IntPtr w = Native.GetWindow(h, 3); w != IntPtr.Zero; w = Native.GetWindow(w, 3))   // GW_HWNDPREV
            {
                Native.RECT r;
                int cloaked;
                if (!Native.IsWindowVisible(w) || (Native.GetWindowLong(w, -20) & 0x80000) != 0 || !Native.GetWindowRect(w, out r)) continue;
                if (r.Left > screen.Left || r.Top > screen.Top || r.Right < screen.Right || r.Bottom < screen.Bottom) continue;
                if (Native.DwmGetWindowAttribute(w, 14, out cloaked, 4) == 0 && cloaked != 0) continue;   // DWMWA_CLOAKED
                return false;
            }
            return true;
        }

        void KeepPlace()
        {
            IntPtr h;
            Native.RECT bar;
            int[] gap = TaskbarGap.Limits;
            if (gap == null || !Bar(out h, out bar)) { if (Visible) Hide(); return; }
            if (!Visible || drawnGap == null || !gap.SequenceEqual(drawnGap) || bar.Top != drawnBar.Top || bar.Bottom != drawnBar.Bottom)
            {
                bool was = Replaces;
                lock (App.Sync) Draw();
                if (Replaces != was && Changed != null) Changed();
                return;
            }
            // Come back above the taskbar after it was raised, without covering menus and flyouts above it.
            for (IntPtr w = Native.GetWindow(Handle, 3); w != IntPtr.Zero; w = Native.GetWindow(w, 3))   // GW_HWNDPREV
                if (w == h) { Raise(); break; }
        }

        void Raise() { Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200); }   // NOSIZE, NOMOVE, NOACTIVATE, NOOWNERZORDER

        public void Draw()
        {
            IntPtr h;
            Native.RECT bar;
            int[] gap = TaskbarGap.Limits;
            if (IconUnits == 0) { Note = null; return; }
            if (TaskbarGap.Failed) Note = "Taskbar not readable: tray icons used";
            if (gap == null || !Bar(out h, out bar)) { if (Visible) Hide(); return; }
            shown = Modules();
            float s = App.Dpi / 96f;
            int space = (int)Math.Round(Gap * s), edge = (int)Math.Round(4 * s);
            // Left of Start by default (a centered taskbar), next to the tray where that gives larger icons.
            string noteLeft, noteTray;
            int left = Fit(IconUnits, s, gap[2], gap[3], bar, shown.Count, out noteLeft);
            int right = Fit(IconUnits, s, gap[0], gap[1], bar, shown.Count, out noteTray);
            bool atLeft = left >= right;
            int icon = atLeft ? left : right;
            Note = atLeft ? noteLeft : noteTray;
            fits = icon > 0;
            if (!fits) { if (Visible) Hide(); drawnGap = gap; drawnBar = bar; return; }
            slot = icon + space;
            int width = slot * shown.Count, height = bar.Bottom - bar.Top;
            using (Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(1, 0, 0, 0));   // invisible, but makes the whole slot clickable
                    for (int i = 0; i < shown.Count; i++)
                        using (Bitmap ic = RenderIcon(shown[i], icon))
                            g.DrawImageUnscaled(ic, i * slot + space / 2, (height - icon) / 2);
                }
                Present(bmp, atLeft ? gap[2] + edge : gap[1] - edge - width, bar.Top);
            }
            drawnGap = gap;
            drawnBar = bar;
            if (!Visible) { Show(); Raise(); }
            if (hover != null && tip.GetToolTip(this) != hover.Tooltip) tip.SetToolTip(this, hover.Tooltip);
        }

        // Icon size in pixels for the space from..to, 0 if not even normal-sized icons fit;
        // a note says why they are smaller than asked for.
        static int Fit(int units, float s, int from, int to, Native.RECT bar, int count, out string note)
        {
            int space = (int)Math.Round(Gap * s), edge = (int)Math.Round(4 * s), normal = (int)Math.Round(16 * s);
            int want = (int)Math.Round(units * s);
            int high = Math.Max(normal, Math.Min(want, bar.Bottom - bar.Top - 2 * edge));
            int room = (to - from - 2 * edge) / Math.Max(1, count) - space;
            if (room < normal) { note = "Too little room on the taskbar: tray icons used"; return 0; }
            int icon = Math.Min(high, room);
            note = null;
            if (icon < want)
                note = (room < high ? "Too little room on the taskbar" : "Taskbar too low")
                    + (icon <= normal ? ": normal size" : ": reduced to " + (int)Math.Round(icon * 100 / (16 * s)) + "%");
            return icon;
        }

        public string Note;   // shown in the Icon size menu

        void Present(Bitmap bmp, int x, int y)
        {
            Bounds = new Rectangle(x, y, bmp.Width, bmp.Height);
            IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen);
            IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(mem, hb);
            try
            {
                Native.POINT pos = new Native.POINT(x, y), zero = new Native.POINT(0, 0);
                Size size = bmp.Size;
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.Alpha = 255;
                blend.Format = 1;   // AC_SRC_ALPHA
                Native.UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref zero, 0, ref blend, 2);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteObject(hb);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        Module At(int x)
        {
            int i = x / slot;
            return x >= 0 && i < shown.Count ? shown[i] : null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Module m = At(e.X);
            if (m == hover) return;
            hover = m;
            tip.SetToolTip(this, m == null ? "" : m.Tooltip);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = null; base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            Module m = At(e.X);
            if (m == null) return;
            if (e.Button == MouseButtons.Left) LeftClick(m);
            else if (e.Button == MouseButtons.Right) RightClick(m);
        }
    }

    // XMG OASIS liquid cooler (LCT21001, LCT22002) over Bluetooth LE; off unless chosen in the menu.
    // The cooler drops its settings when the connection ends, so the connection is held open and the speeds are
    // sent again every few seconds. Only one program can hold it: not while XMG Control Center's service runs.
    // Limits: never off, fan from 30 %, pump from 60 %; full speed when no fresh CPU temperature is known.
    class Oasis
    {
        public static readonly string[] Modes = { "Off (not controlled)", "Automatic", "Quiet", "Balanced", "Maximum" };
        public static readonly string[] Lights = { "Leave as is", "Colorful tank, white fan", "White", "Red", "Green", "Blue",
            "Breathing white", "Breathing red", "Breathing green", "Breathing blue", "Breathing colors", "Colorful tank, fan cycles colors", "Dark (off)" };
        const string Key = @"Software\WinStats";

        public static float Temp;            // set by the CPU module
        public static DateTime TempAt = DateTime.MinValue;

        volatile int mode, light;
        volatile bool stop;
        int sentLight = -1;
        Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        public volatile string State = "";
        public volatile bool Connected;
        public volatile int Fan, Pump;       // last speeds the cooler accepted, in percent

        public Oasis()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
            {
                mode = Math.Max(0, Math.Min(Modes.Length - 1, Convert.ToInt32(k.GetValue("Oasis", 0))));
                light = Math.Max(0, Math.Min(Lights.Length - 1, Convert.ToInt32(k.GetValue("OasisLight", 0))));
            }
            if (mode > 0) Start();
        }

        public int Mode { get { return mode; } }
        public int Light { get { return light; } }

        public void SetMode(int m)
        {
            mode = m;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Oasis", m);
            if (m > 0) Start();
            wake.Set();
        }

        public void SetLight(int l)
        {
            light = l;
            sentLight = -1;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("OasisLight", l);
            wake.Set();
        }

        void Start()
        {
            if (thread != null) return;
            State = "Connecting";
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
        }

        public void Stop()
        {
            stop = true;
            wake.Set();
            if (thread != null) thread.Join(2000);
        }

        // Speeds for a mode: fan %, pump %, pump voltage code (0 = 11 V, 3 = 8 V).
        // Full speed in every mode when the temperature is unknown (<= 0) or 92 degrees and more.
        public static int[] Speeds(int mode, float temp)
        {
            if (mode == 4 || temp <= 0 || float.IsNaN(temp) || temp >= 92) return new[] { 100, 100, 0 };
            if (mode == 2) return new[] { 30, 60, 3 };
            if (mode == 3) return new[] { 60, 60, 3 };
            if (temp >= 85) return new[] { 100, 100, 0 };
            int fan = (int)Math.Round(30 + 70 * Math.Max(0, temp - 55) / 30);   // 30 % up to 55 degrees, 100 % at 85
            return temp >= 80 ? new[] { fan, 100, 0 } : temp >= 70 ? new[] { fan, 80, 3 } : new[] { fan, 60, 3 };
        }

        public static byte[] FanFrame(int p) { return new byte[] { 0xFE, 0x1B, 1, (byte)Math.Max(30, Math.Min(100, p)), 0, 0, 0, 0xEF }; }
        public static byte[] PumpFrame(int p, int v) { return new byte[] { 0xFE, 0x1C, 1, (byte)Math.Max(60, Math.Min(100, p)), (byte)(v == 0 ? 0 : 3), 0, 0, 0xEF }; }

        // Colorful tank with the fan at a hue of 0 to 359 degrees.
        public static byte[] CycleFrame(int hue)
        {
            Func<int, byte> part = delegate(int shift)   // full colors only: 255, ramping over 60 degrees, or 0
            {
                int h = (hue + shift) % 360;
                return (byte)(h < 60 || h >= 300 ? 255 : h < 120 ? 255 * (120 - h) / 60 : h >= 240 ? 255 * (h - 240) / 60 : 0);
            };
            return new byte[] { 0xFE, 0x1E, 1, part(0), part(240), part(120), 2, 0xEF };
        }

        public static byte[] LightFrame(int l)
        {
            int color = l >= 6 && l <= 9 ? l - 4 : l;   // breathing uses the same four colors
            byte r = (byte)(color == 2 || color == 3 ? 255 : 0), g = (byte)(color == 2 || color == 4 ? 255 : 0), b = (byte)(color == 2 || color == 5 ? 255 : 0);
            int effect = l == 1 ? 2 : l == 10 ? 3 : l >= 6 ? 1 : 0;   // 0 steady, 1 breathing, 2 colorful, 3 breathing colors
            if (l == 1) r = g = b = 255;   // the colorful effect runs on the tank only, the fan shows this color
            if (l == 10) g = 128;
            if (l == 11) return CycleFrame(0);
            if (l == 12) return new byte[] { 0xFE, 0x1E, 0, 0, 0, 0, 0, 0xEF };   // lighting only; fan and pump keep running
            return new byte[] { 0xFE, 0x1E, 1, r, g, b, (byte)effect, 0xEF };
        }

        void Loop()
        {
            OasisLink link = null;
            float held = 0;                      // temperature the automatic mode goes by
            DateTime heldAt = DateTime.MinValue, sentAt = DateTime.MinValue;
            int[] last = null;
            int hue = 0;
            while (!stop)
            {
                try
                {
                    if (mode == 0 || ControlCenterRuns())
                    {
                        if (link != null) { link.Dispose(); link = null; }
                        Connected = false;
                        last = null;
                        State = mode == 0 ? "" : "Waiting: Control Center's service is running";
                    }
                    else
                    {
                        if (link == null)
                        {
                            State = "Connecting";
                            link = OasisLink.Open(delegate { State = "Searching for the cooler (up to a minute)"; });
                            last = null;
                            sentLight = -1;
                            if (link == null) State = "Not found (switched off, or used by another app)";
                        }
                        if (link != null)
                        {
                            // Up at once, down only after 30 s below.
                            float t = (DateTime.UtcNow - TempAt).TotalSeconds < 30 ? Temp : 0;
                            if (t <= 0) held = 0;
                            else if (held <= 0 || t >= held) { held = t; heldAt = DateTime.UtcNow; }
                            else if ((DateTime.UtcNow - heldAt).TotalSeconds > 30) { held = t; heldAt = DateTime.UtcNow; }
                            int[] want = Speeds(mode, held);
                            if (last == null || !want.SequenceEqual(last) || (DateTime.UtcNow - sentAt).TotalSeconds >= 10)
                            {
                                link.Send(PumpFrame(want[1], want[2]));
                                link.Send(FanFrame(want[0]));
                                Pump = want[1]; Fan = want[0];
                                last = want;
                                sentAt = DateTime.UtcNow;
                            }
                            int l = light;
                            if (l == 11) { hue = (hue + 15) % 360; link.Send(CycleFrame(hue)); sentLight = l; }
                            else if (l > 0 && sentLight != l) { link.Send(LightFrame(l)); sentLight = l; }
                            Connected = true;
                            State = "Connected";
                        }
                    }
                }
                catch (Exception e)
                {
                    Connected = false;
                    last = null;
                    try { if (link != null) link.Dispose(); } catch { }
                    link = null;
                    State = "Connection lost: " + e.Message;
                }
                wake.WaitOne(Connected || mode == 0 ? 2000 : 5000);
            }
            try { if (link != null) link.Dispose(); } catch { }
            Connected = false;
        }

        static bool ControlCenterRuns()
        {
            foreach (string n in new[] { "GCUService", "GCUBridge" })
            {
                Process[] p = Process.GetProcessesByName(n);
                foreach (Process x in p) x.Dispose();
                if (p.Length > 0) return true;
            }
            return false;
        }
    }

    // The Bluetooth connection, in its own class so the Windows Runtime types only load when used.
    class OasisLink : IDisposable
    {
        BluetoothLEDevice dev;
        GattDeviceService svc;
        GattCharacteristic rx;

        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op, int seconds)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                if (DateTime.UtcNow > end) { op.Cancel(); throw new TimeoutException("no answer"); }
                Thread.Sleep(10);
            }
            return op.GetResults();
        }

        // Finds the cooler by its name and opens it; null if there is none or it is in use.
        public static OasisLink Open(Action searching)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\WinStats"))
            {
                string known = Convert.ToString(k.GetValue("OasisDevice", ""));
                OasisLink l = known.Length > 0 ? TryOpen(known) : null;
                if (l != null) return l;
                searching();
                foreach (string selector in new[] {
                    BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                    BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(false) })
                    foreach (DeviceInformation d in Wait(DeviceInformation.FindAllAsync(selector), 60))
                    {
                        if (!Regex.IsMatch(d.Name ?? "", @"LCT2(1001|2002)")) continue;
                        l = TryOpen(d.Id);
                        if (l == null) continue;
                        k.SetValue("OasisDevice", d.Id);
                        return l;
                    }
            }
            return null;
        }

        static OasisLink TryOpen(string id)
        {
            OasisLink l = new OasisLink();
            try
            {
                l.dev = Wait(BluetoothLEDevice.FromIdAsync(id), 15);
                if (l.dev != null)
                {
                    l.svc = Wait(l.dev.GetGattServicesForUuidAsync(new Guid("6e400001-b5a3-f393-e0a9-e50e24dcca9e"), BluetoothCacheMode.Uncached), 15).Services.FirstOrDefault();
                    if (l.svc != null)
                        l.rx = Wait(l.svc.GetCharacteristicsForUuidAsync(new Guid("6e400002-b5a3-f393-e0a9-e50e24dcca9e")), 15).Characteristics.FirstOrDefault();
                    if (l.rx != null) return l;
                }
            }
            catch { }
            l.Dispose();
            return null;
        }

        public void Send(byte[] frame)
        {
            DataWriter w = new DataWriter();
            w.WriteBytes(frame);
            GattCommunicationStatus st = Wait(rx.WriteValueAsync(w.DetachBuffer(), GattWriteOption.WriteWithResponse), 10);
            if (st != GattCommunicationStatus.Success) throw new IOException(st.ToString());
        }

        public void Dispose()
        {
            if (svc != null) svc.Dispose();
            if (dev != null) dev.Dispose();
            svc = null; dev = null; rx = null;
        }
    }

    class App : ApplicationContext
    {
        public static readonly object Sync = new object();
        const string Key = @"Software\WinStats";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const int SmallIconWidth = 49;   // SM_CXSMICON
        static readonly string[] Styles = {
            "Mini (label + value)", "Bar with letter", "Line chart", "Bar with symbol", "Symbol with value",
            "Segmented meters", "Load rings", "Large readings"
        };

        List<Module> mods;
        HashSet<string> disabled = new HashSet<string>();
        WidgetStyle style;
        volatile int interval;  // 0 = adaptive, otherwise fixed seconds
        volatile bool detailsOpen;
        readonly AutoResetEvent reschedule = new AutoResetEvent(false);
        readonly Stopwatch quiet = new Stopwatch();
        readonly Stopwatch processTimer = new Stopwatch();
        Control ui = new Control();
        Popup popup = new Popup();
        ContextMenuStrip menu = new ContextMenuStrip();
        TaskbarStrip strip = new TaskbarStrip();
        public static Oasis Cooler;
        static readonly int[] IconUnits = { 0, 20, 24, 28, 32 };   // 0 = normal tray icons (16)
        Thread worker;
        volatile bool running = true, wantProcs;

        public static List<Module> CreateModules()
        {
            List<Module> list = new List<Module>();
            Func<Module>[] makers = {
                () => new CpuModule(), () => new GpuModule(), () => new RamModule(),
                () => new DiskModule(), () => new NetModule(), () => new BatteryModule(), () => new BluetoothModule(), () => new DisplayModule()
            };
            foreach (Func<Module> make in makers)
            {
                try { Module m = make(); if (m.Available) list.Add(m); } catch { }
            }
            return list;
        }

        // DPI of the taskbar that hosts the tray, read live so a changed display scale is picked up.
        public static int Dpi
        {
            get
            {
                try
                {
                    IntPtr h = Native.FindWindow("Shell_TrayWnd", null);
                    int d = h == IntPtr.Zero ? 0 : (int)Native.GetDpiForWindow(h);
                    if (d > 0) return d;
                    d = (int)Native.GetDpiForSystem();
                    if (d > 0) return d;
                }
                catch { }
                return 96;
            }
        }

        // Exact pixel size of a tray icon at that DPI (SM_CXSMICON: 16 px at 100%, 24 px at 150%, 32 px at 200%).
        static int IconSize
        {
            get
            {
                int dpi = Dpi;
                try
                {
                    int size = Native.GetSystemMetricsForDpi(SmallIconWidth, (uint)dpi);
                    if (size > 0) return size;
                }
                catch (EntryPointNotFoundException) { return Math.Max(16, Native.GetSystemMetrics(SmallIconWidth)); }
                return Math.Max(16, (int)Math.Round(16 * dpi / 96f));
            }
        }

        static Bitmap Render(Module m, int size, Color fg, WidgetStyle style)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;   // pixel centres at .5, so snapped strokes fill whole pixels
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                m.DrawIcon(g, size, fg, style);
            }
            return bmp;
        }

        public App()
        {
            IntPtr force = ui.Handle;   // needed for BeginInvoke from the worker
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
            {
                foreach (string s in Convert.ToString(k.GetValue("Disabled", "")).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) disabled.Add(s);
                style = (WidgetStyle)Math.Max(0, Math.Min(Styles.Length - 1, Convert.ToInt32(k.GetValue("Style", 0))));
                int saved = Convert.ToInt32(k.GetValue("Interval", 0));
                interval = saved == 1 || saved == 2 || saved == 5 ? saved : 0;
                Module.PercentSign = Convert.ToInt32(k.GetValue("PercentSign", 0)) != 0;
                int units = Convert.ToInt32(k.GetValue("IconSize", 0));
                strip.IconUnits = IconUnits.Contains(units) ? units : 0;
            }
            mods = CreateModules();
            GpuModule gpu = mods.OfType<GpuModule>().FirstOrDefault();
            if (gpu != null)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) gpu.Selected = Convert.ToString(k.GetValue("Gpu", ""));
            }
            DiskModule disk = mods.OfType<DiskModule>().FirstOrDefault();
            if (disk != null)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) disk.Selected = Convert.ToString(k.GetValue("Disk", ""));
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                foreach (Module m in mods.Where(x => x.Readings != null))
                {
                    // "Readings.X" holds the ticked readings as bits; older versions stored one "Reading.X".
                    int all = (1 << m.Readings.Length) - 1;
                    int one = Math.Max(0, Math.Min(m.Readings.Length - 1, Convert.ToInt32(k.GetValue("Reading." + m.Name, 0))));
                    SetShown(m, Convert.ToInt32(k.GetValue("Readings." + m.Name, 1 << one)) & all);
                    for (int i = 0; i < m.Readings.Length; i++) m.Extras.Add(new ReadingIcon(m, i));
                }
            Cooler = new Oasis();
            popup.VisibleChanged += delegate
            {
                detailsOpen = popup.Visible;
                if (!detailsOpen) wantProcs = false;
                if (interval == 0) reschedule.Set();
            };
            BuildMenu();
            foreach (Module m in mods)
            {
                try { m.Update(0); m.PresentExtras(); } catch { }
            }
            // Extra icons are created after all modules, so the modules' tray icons keep their ids (and with them
            // where the user placed them in the taskbar settings).
            foreach (Module m in Icons)
            {
                Module mod = m;
                mod.Tray = new NotifyIcon();
                mod.Tray.ContextMenuStrip = menu;
                mod.Tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(mod); };
            }
            // The order the tray uses: each module with its extra icons beside it.
            strip.Modules = () => mods.SelectMany(m => new[] { m }.Concat(m.Extras.Cast<Module>())).Where(IconVisible).Reverse().ToList();
            strip.RenderIcon = (m, size) => Render(m, size, U.Light("SystemUsesLightTheme") ? Color.Black : Color.White, style);
            strip.LeftClick = Toggle;
            strip.Changed = RefreshUi;
            strip.RightClick = delegate
            {
                Native.SetForegroundWindow(menu.Handle);   // so the menu closes when clicking elsewhere
                menu.Show(Cursor.Position);
            };
            strip.SetSize(strip.IconUnits);
            RefreshUi();
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
        }

        // Every tray icon: the modules, then their extra reading icons.
        IEnumerable<Module> Icons { get { return mods.Concat(mods.SelectMany(m => m.Extras.Cast<Module>())); } }

        bool IconVisible(Module m)
        {
            ReadingIcon x = m as ReadingIcon;
            Module owner = x != null ? x.Owner : m;
            return !disabled.Contains(owner.Name) && (x == null || owner.ShowsExtra(x));
        }

        // The module's own icon shows the first ticked reading.
        static void SetShown(Module m, int bits)
        {
            if (bits == 0) bits = 1;
            m.Shown = bits;
            int first = 0;
            while (((bits >> first) & 1) == 0) first++;
            m.Reading = first;
        }

        internal static int PollSeconds(int fixedSeconds, bool interactive, long quietMs, bool saving, bool idle)
        {
            if (fixedSeconds > 0) return fixedSeconds;
            if (interactive || quietMs < 5000) return 1;
            return saving || idle ? 5 : 2;
        }

        int NextInterval()
        {
            int seconds = interval;
            bool saving = false, idle = false;
            bool interactive = detailsOpen || Cooler.Mode > 0;
            if (seconds == 0 && !interactive && quiet.ElapsedMilliseconds >= 5000)
            {
                Native.SYSTEM_POWER_STATUS power;
                saving = Native.GetSystemPowerStatus(out power) && (power.ACLineStatus == 0 || (power.SystemStatusFlag & 1) != 0);
                Native.LASTINPUTINFO input = new Native.LASTINPUTINFO { Size = 8 };
                idle = Native.GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) >= 60000;
            }
            return PollSeconds(seconds, interactive, quiet.ElapsedMilliseconds, saving, idle);
        }

        void Loop()
        {
            Stopwatch sw = Stopwatch.StartNew();
            quiet.Restart();
            while (running)
            {
                // Changing the interval or opening a popup can shorten a pending 5 s wait.
                // Keep the original sample time so a wake-up never produces a near-zero delta.
                long remaining = NextInterval() * 1000 - sw.ElapsedMilliseconds;
                if (reschedule.WaitOne((int)Math.Max(50, remaining))) continue;
                lock (Sync)
                {
                    if (!running) return;
                    double dt = sw.Elapsed.TotalSeconds;
                    sw.Restart();
                    foreach (Module m in mods)
                    {
                        if (disabled.Contains(m.Name) && !(m is CpuModule && Cooler.Mode > 0)) continue;   // the cooler needs the CPU temperature
                        try { m.Update(dt); m.PresentExtras(); } catch { }
                        if (m.Busy) quiet.Restart();
                    }
                    if (wantProcs)
                    {
                        double elapsed = processTimer.Elapsed.TotalSeconds;
                        processTimer.Restart();
                        try { Procs.Sample(elapsed); } catch { }
                    }
                }
                try { ui.BeginInvoke(new Action(RefreshUi)); } catch { }
            }
        }

        void RefreshUi()
        {
            if (!running) return;
            Color fg = U.Light("SystemUsesLightTheme") ? Color.Black : Color.White;
            int size = IconSize;
            lock (Sync)
            {
                strip.Draw();   // first: it decides whether the tray icons are needed
                foreach (Module m in Icons)
                {
                    if (!IconVisible(m) || strip.Replaces) continue;
                    using (Bitmap bmp = Render(m, size, fg, style))
                    {
                        IntPtr h = bmp.GetHicon();
                        Icon old = m.Tray.Icon;
                        m.Tray.Icon = Icon.FromHandle(h);
                        if (old != null) old.Dispose();
                        if (m.HIcon != IntPtr.Zero) Native.DestroyIcon(m.HIcon);
                        m.HIcon = h;
                    }
                    m.Tray.Text = m.Tooltip.Length > 63 ? m.Tooltip.Substring(0, 63) : m.Tooltip;
                }
                ShowTrayIcons();
                wantProcs = popup.Visible && popup.M != null && popup.M.WantsProcesses;
                if (popup.Visible) popup.RefreshData();
            }
        }

        // With larger icons on the taskbar the tray icons would only repeat them.
        void ShowTrayIcons()
        {
            foreach (Module m in Icons)
            {
                bool show = !strip.Replaces && IconVisible(m);
                if (m.Tray.Visible != show) m.Tray.Visible = show;
            }
        }

        void Toggle(Module m)
        {
            ContextMenuStrip own = m.ClickMenu();
            if (own != null)
            {
                Native.SetForegroundWindow(own.Handle);   // so the menu closes when clicking elsewhere
                own.Show(Cursor.Position);
                return;
            }
            if (popup.Visible && popup.M == m) { popup.Hide(); return; }
            // The click that closed the popup (via deactivation) should not reopen it.
            if (popup.M == m && (DateTime.UtcNow - popup.HiddenAt).TotalMilliseconds < 400) return;
            lock (Sync)
            {
                if (m.WantsProcesses) { processTimer.Restart(); try { Procs.Sample(0); } catch { } }
                wantProcs = m.WantsProcesses;
                popup.ShowFor(m, Cursor.Position);
            }
        }

        void Save()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
            {
                k.SetValue("Disabled", string.Join(",", disabled.ToArray()));
                k.SetValue("Style", (int)style);
                k.SetValue("Interval", interval);
                k.SetValue("IconSize", strip.IconUnits);
                k.SetValue("PercentSign", Module.PercentSign ? 1 : 0);
            }
        }

        static bool Autostart
        {
            get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("WinStats") != null; }
            set
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("WinStats", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("WinStats", false);
                }
            }
        }

        void BuildMenu()
        {
            ToolStripMenuItem modules = new ToolStripMenuItem("Modules");
            foreach (Module m in mods)
            {
                Module mod = m;
                ToolStripMenuItem it = new ToolStripMenuItem(mod.Name);
                it.Tag = mod;
                it.Click += delegate
                {
                    lock (Sync)
                    {
                        if (disabled.Contains(mod.Name)) disabled.Remove(mod.Name);
                        else if (mods.Count(x => !disabled.Contains(x.Name)) > 1) disabled.Add(mod.Name);   // keep at least one icon
                    }
                    Save();
                    RefreshUi();
                };
                modules.DropDownItems.Add(it);
            }

            ToolStripMenuItem widget = new ToolStripMenuItem("Widget");
            for (int i = 0; i < Styles.Length; i++)
            {
                WidgetStyle option = (WidgetStyle)i;
                widget.DropDownItems.Add(new ToolStripMenuItem(Styles[i], null, delegate { style = option; Save(); RefreshUi(); }));
            }
            widget.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem percent = new ToolStripMenuItem("Small % sign", null, delegate { Module.PercentSign = !Module.PercentSign; Save(); RefreshUi(); });
            widget.DropDownItems.Add(percent);

            ToolStripMenuItem sizes = new ToolStripMenuItem("Icon size");
            foreach (int u in IconUnits)
            {
                int n = u;
                ToolStripMenuItem it = new ToolStripMenuItem(n == 0 ? "Normal (tray icons)" : n * 100 / 16 + "%", null, delegate { strip.SetSize(n); Save(); RefreshUi(); });
                it.Tag = n;
                sizes.DropDownItems.Add(it);
            }
            // Why the icons are smaller than chosen, or back in the tray.
            ToolStripSeparator noteLine = new ToolStripSeparator();
            ToolStripMenuItem note = new ToolStripMenuItem();
            note.Enabled = false;
            sizes.DropDownItems.Add(noteLine);
            sizes.DropDownItems.Add(note);
            sizes.DropDownOpening += delegate
            {
                string text = strip.Note;
                note.Text = text ?? "";
                note.Visible = noteLine.Visible = text != null;
            };

            int[] secs = { 0, 1, 2, 5 };
            ToolStripMenuItem rate = new ToolStripMenuItem("Update interval");
            foreach (int sec in secs)
            {
                int n = sec;
                ToolStripMenuItem it = new ToolStripMenuItem(n == 0 ? "Adaptive (1–5 s)" : n + " s",
                    null, delegate { interval = n; reschedule.Set(); Save(); });
                it.Tag = n;
                rate.DropDownItems.Add(it);
            }

            ToolStripMenuItem auto = new ToolStripMenuItem("Start with Windows", null, delegate { Autostart = !Autostart; });

            // Which graphics adapter the GPU icon follows; the entries are filled in when the menu opens.
            GpuModule gpu = mods.OfType<GpuModule>().FirstOrDefault();
            ToolStripMenuItem gpuMenu = new ToolStripMenuItem("GPU shown");
            Action fillGpu = delegate
            {
                gpuMenu.DropDownItems.Clear();
                List<string> choices = new List<string>();
                choices.Add("");
                choices.AddRange(gpu.AdapterNames());
                foreach (string c in choices)
                {
                    string name = c;
                    ToolStripMenuItem it = new ToolStripMenuItem(name.Length == 0 ? "Busiest (automatic)" : name);
                    it.Checked = gpu.Selected == name;
                    it.Click += delegate
                    {
                        gpu.Selected = name;
                        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Gpu", name);
                    };
                    gpuMenu.DropDownItems.Add(it);
                }
            };

            // Which disk the Disk icons follow; the entries are filled in when the menu opens.
            DiskModule disk = mods.OfType<DiskModule>().FirstOrDefault();
            ToolStripMenuItem diskMenu = new ToolStripMenuItem("Drive shown");
            Action fillDisk = delegate
            {
                diskMenu.DropDownItems.Clear();
                foreach (string[] c in disk.DriveChoices())
                {
                    string key = c[0];
                    ToolStripMenuItem it = new ToolStripMenuItem(c[1]);
                    it.Checked = disk.Selected == key;
                    it.Click += delegate
                    {
                        lock (Sync)
                        {
                            disk.Selected = key;
                            // The icons now follow another disk.
                            disk.History.Clear();
                            foreach (ReadingIcon x in disk.Extras) x.History.Clear();
                            try { disk.ShowSelected(); disk.PresentExtras(); } catch { }
                        }
                        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue("Disk", key);
                        RefreshUi();
                    };
                    diskMenu.DropDownItems.Add(it);
                    if (key == "*") diskMenu.DropDownItems.Add(new ToolStripSeparator());
                }
            };

            // What the icons show, for modules that offer a choice; each ticked reading gets its own icon.
            ToolStripMenuItem shows = new ToolStripMenuItem("Icon shows");
            foreach (Module m in mods.Where(x => x.Readings != null))
            {
                Module mod = m;
                ToolStripMenuItem sub = new ToolStripMenuItem(mod.Name);
                for (int i = 0; i < mod.Readings.Length; i++)
                {
                    int n = i;
                    ToolStripMenuItem it = new ToolStripMenuItem(mod.Readings[i]);
                    it.Click += delegate
                    {
                        lock (Sync)
                        {
                            int bits = mod.Shown ^ (1 << n);
                            if (bits == 0) return;   // keep at least one icon
                            SetShown(mod, bits);
                            // The icons may now show other readings, in other units.
                            mod.History.Clear();
                            foreach (ReadingIcon x in mod.Extras) x.History.Clear();
                            try { mod.Present(mod, mod.Reading); mod.PresentExtras(); } catch { }
                            it.Checked = (bits >> n & 1) != 0;
                        }
                        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                        {
                            k.SetValue("Readings." + mod.Name, mod.Shown);
                            k.SetValue("Reading." + mod.Name, mod.Reading);   // for older versions
                        }
                        RefreshUi();
                    };
                    sub.DropDownItems.Add(it);
                }
                sub.DropDownOpening += delegate
                {
                    for (int i = 0; i < sub.DropDownItems.Count; i++) ((ToolStripMenuItem)sub.DropDownItems[i]).Checked = (mod.Shown >> i & 1) != 0;
                };
                // Stay open, so several readings can be ticked in one go.
                sub.DropDown.Closing += delegate(object s, ToolStripDropDownClosingEventArgs e)
                {
                    if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
                };
                shows.DropDownItems.Add(sub);
            }

            menu.Items.Add(modules);
            menu.Items.Add(widget);
            menu.Items.Add(sizes);
            if (shows.DropDownItems.Count > 0) menu.Items.Add(shows);
            if (gpu != null) { fillGpu(); menu.Items.Add(gpuMenu); }
            if (disk != null) { fillDisk(); menu.Items.Add(diskMenu); }
            ToolStripMenuItem oasis = new ToolStripMenuItem("OASIS cooler");
            for (int i = 0; i < Oasis.Modes.Length; i++)
            {
                int n = i;
                ToolStripMenuItem it = new ToolStripMenuItem(Oasis.Modes[i], null, delegate { Cooler.SetMode(n); reschedule.Set(); });
                it.Tag = n;
                oasis.DropDownItems.Add(it);
            }
            oasis.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem lights = new ToolStripMenuItem("Lighting");
            for (int i = 0; i < Oasis.Lights.Length; i++)
            {
                int n = i;
                lights.DropDownItems.Add(new ToolStripMenuItem(Oasis.Lights[i], null, delegate { Cooler.SetLight(n); }));
            }
            oasis.DropDownItems.Add(lights);
            ToolStripMenuItem oasisState = new ToolStripMenuItem();
            oasisState.Enabled = false;
            oasis.DropDownItems.Add(oasisState);
            oasis.DropDownOpening += delegate
            {
                foreach (ToolStripMenuItem it in oasis.DropDownItems.OfType<ToolStripMenuItem>().Where(x => x.Tag != null)) it.Checked = (int)it.Tag == Cooler.Mode;
                for (int i = 0; i < lights.DropDownItems.Count; i++) ((ToolStripMenuItem)lights.DropDownItems[i]).Checked = i == Cooler.Light;
                oasisState.Text = Cooler.State;
                oasisState.Visible = Cooler.Mode > 0;
            };
            menu.Items.Add(oasis);
            menu.Items.Add(rate);
            menu.Items.Add(auto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Task Manager", null, delegate { try { Process.Start("taskmgr.exe"); } catch { } });
            menu.Items.Add("Quit WinStats", null, delegate { Quit(); });
            menu.Opening += delegate
            {
                foreach (ToolStripMenuItem it in modules.DropDownItems) it.Checked = !disabled.Contains(((Module)it.Tag).Name);
                for (int i = 0; i < Styles.Length; i++) ((ToolStripMenuItem)widget.DropDownItems[i]).Checked = i == (int)style;
                percent.Checked = Module.PercentSign;
                foreach (ToolStripMenuItem it in sizes.DropDownItems.OfType<ToolStripMenuItem>().Where(x => x.Tag != null)) it.Checked = (int)it.Tag == strip.IconUnits;
                foreach (ToolStripMenuItem it in rate.DropDownItems) it.Checked = (int)it.Tag == interval;
                auto.Checked = Autostart;
                if (gpu != null) fillGpu();
                if (disk != null) fillDisk();
            };
        }

        void Quit()
        {
            running = false;
            reschedule.Set();
            Cooler.Stop();
            lock (Sync) foreach (GpuModule gpu in mods.OfType<GpuModule>()) gpu.CloseDrivers();
            strip.SetSize(0);
            foreach (Module m in Icons)
            {
                m.Tray.Visible = false;
                m.Tray.Dispose();
                if (m.HIcon != IntPtr.Zero) Native.DestroyIcon(m.HIcon);
            }
            ExitThread();
        }

        // "WinStats.exe --preview out.png": renders all widgets and popups into an image (for checking the drawing code).
        // With a module name ("--preview out.png CPU") it samples for a while and renders only that module's popup.
        public static void Preview(string path, string only)
        {
            // Previews feed the README, so numbers use English formatting ("3.49 GHz") whatever Windows is set to.
            System.Globalization.CultureInfo en = new System.Globalization.CultureInfo("en-US");
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = en;
            Thread.CurrentThread.CurrentCulture = en;
            List<Module> mods = CreateModules();
            GpuModule gpu = mods.OfType<GpuModule>().FirstOrDefault();
            if (only != null) mods = mods.Where(m => string.Equals(m.Name, only, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mods.Count == 0) return;
            for (int i = 0; i < (only == null ? 4 : 45); i++)
            {
                foreach (Module m in mods) { try { m.Update(i == 0 ? 0 : 1); } catch { } }
                Procs.Sample(i == 0 ? 0 : 1);
                Thread.Sleep(1000);
            }
            if (gpu != null) gpu.CloseDrivers();
            if (only != null)
            {
                using (Popup one = new Popup())
                {
                    int h = one.SetModule(mods[0]);
                    using (Bitmap bmp = new Bitmap(one.W, h))
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        one.PaintTo(g, one.W, h);
                        bmp.Save(path, ImageFormat.Png);
                    }
                }
                return;
            }
            int size = IconSize, zoom = 4, cell = size * zoom + 12;
            using (Popup popup = new Popup())
            {
                int maxH = mods.Max(m => popup.SetModule(m));   // also sets the popup's scale
                int pw = popup.W, top = Styles.Length * cell + 12;
                using (Bitmap bmp = new Bitmap(Math.Max(mods.Count * (pw + 12) + 12, 400), top + maxH + 12))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(28, 28, 28));
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    for (int st = 0; st < Styles.Length; st++)
                        for (int i = 0; i < mods.Count; i++)
                            using (Bitmap ic = Render(mods[i], size, Color.White, (WidgetStyle)st))
                                g.DrawImage(ic, new Rectangle(12 + i * cell, 12 + st * cell, size * zoom, size * zoom));
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                    for (int i = 0; i < mods.Count; i++)
                    {
                        int h = popup.SetModule(mods[i]);
                        g.ResetTransform();
                        g.TranslateTransform(12 + i * (pw + 12), top);
                        g.SetClip(new Rectangle(0, 0, pw, h));
                        popup.PaintTo(g, pw, h);
                        g.ResetClip();
                    }
                    bmp.Save(path, ImageFormat.Png);
                }
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // Use the taskbar's physical pixel size when drawing the icons and popup.
            bool pm = false;
            try { pm = Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            if (!pm) Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length >= 2 && args[0] == "--preview") { App.Preview(args[1], args.Length > 2 ? args[2] : null); return; }
            if (args.Length == 2 && args[0] == "--monitors")   // read-only: lists monitors and their inputs into a text file
            {
                DisplayModule d = new DisplayModule();
                d.ScanNow(true);
                File.WriteAllText(args[1], d.Describe());
                return;
            }
            if (args.Length == 2 && args[0] == "--oasis")   // read-only: the frames the cooler would get, without Bluetooth
            {
                StringBuilder sb = new StringBuilder();
                for (int m = 1; m < Oasis.Modes.Length; m++)
                    foreach (float t in new[] { 0f, float.NaN, 40f, 55f, 69f, 70f, 79f, 80f, 84f, 85f, 100f })
                    {
                        int[] v = Oasis.Speeds(m, t);
                        sb.AppendLine(Oasis.Modes[m] + " " + t + ": " + BitConverter.ToString(Oasis.FanFrame(v[0])) + "  " + BitConverter.ToString(Oasis.PumpFrame(v[1], v[2])));
                    }
                for (int h = 0; h < 360; h += 60) sb.AppendLine("Cycle " + h + ": " + BitConverter.ToString(Oasis.CycleFrame(h)));
                for (int l = 1; l < Oasis.Lights.Length; l++) sb.AppendLine(Oasis.Lights[l] + ": " + BitConverter.ToString(Oasis.LightFrame(l)));
                File.WriteAllText(args[1], sb.ToString());
                return;
            }
            bool created;
            using (Mutex mx = new Mutex(true, "WinStats.SingleInstance", out created))
            {
                if (!created) return;
                Application.Run(new App());
            }
        }
    }
}
