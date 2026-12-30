using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LogiTray
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayApp());
        }
    }

    /// <summary>一次电量读取的结果。</summary>
    internal sealed class BatteryInfo
    {
        public bool Ok;
        public int Soc;
        public int Charging;
        public int ExternalPower;
        public int LevelFlags;
        public string DeviceName = "罗技无线鼠标";
        public string Error = "";
    }

    /// <summary>
    /// 通过 Logitech HID++ 2.0 直接向 LIGHTSPEED 接收器查询已配对设备的电量。
    /// 只使用 Windows 自带接口（hid.dll / setupapi.dll），不依赖 G HUB 或任何第三方库。
    /// </summary>
    internal static class Hidpp
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HidpCaps
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved1;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)] public ushort[] Reserved2;
        }

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pre);
        [DllImport("hid.dll")]
        private static extern bool HidD_FreePreparsedData(IntPtr pre);
        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr pre, ref HidpCaps caps);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        private static extern bool HidD_GetProductString(IntPtr h, StringBuilder buffer, int bufferLength);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devs, IntPtr devInfo, ref Guid g, uint index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devs, ref SpDeviceInterfaceData data, IntPtr detail, uint size, out uint needed, IntPtr devInfo);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devs);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr h, byte[] buf, uint n, out uint written, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(IntPtr h, byte[] buf, uint n, out uint read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(IntPtr h, IntPtr ov);

        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareRead = 1;
        private const uint FileShareWrite = 2;
        private const uint OpenExisting = 3;
        private const uint DigcfPresent = 0x02;
        private const uint DigcfDeviceInterface = 0x10;

        private const int LogitechVendorId = 0x046D;
        private const int ProbeTimeoutMs = 600;
        private const int ReadTimeoutMs = 1200;

        private static string lastGoodPath;

        private sealed class Endpoint
        {
            public string Path;
            public string Product;
        }

        private static bool IsLogitechPath(string path)
        {
            string lower = path.ToLowerInvariant();
            return lower.IndexOf("vid_046d") >= 0;
        }

        private static string GetProductString(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            if (HidD_GetProductString(h, sb, sb.Capacity * 2))
            {
                return sb.ToString().Trim();
            }
            return "";
        }

        private static List<Endpoint> FindEndpoints()
        {
            List<Endpoint> endpoints = new List<Endpoint>();
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr devs = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
            if (devs == IntPtr.Zero || devs.ToInt64() == -1L)
            {
                return endpoints;
            }

            SpDeviceInterfaceData did = new SpDeviceInterfaceData();
            did.cbSize = Marshal.SizeOf(typeof(SpDeviceInterfaceData));
            uint index = 0;
            try
            {
                while (SetupDiEnumDeviceInterfaces(devs, IntPtr.Zero, ref hidGuid, index, ref did))
                {
                    index++;
                    uint needed = 0;
                    SetupDiGetDeviceInterfaceDetail(devs, ref did, IntPtr.Zero, 0, out needed, IntPtr.Zero);
                    if (needed == 0)
                    {
                        continue;
                    }
                    string path = null;
                    IntPtr buffer = Marshal.AllocHGlobal((int)needed);
                    try
                    {
                        Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(devs, ref did, buffer, needed, out needed, IntPtr.Zero))
                        {
                            path = Marshal.PtrToStringAuto(IntPtr.Add(buffer, 4));
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                    if (path == null || !IsLogitechPath(path))
                    {
                        continue;
                    }

                    IntPtr h = OpenHandle(path);
                    if (h.ToInt64() == -1L)
                    {
                        continue;
                    }
                    try
                    {
                        int outLen = GetOutLength(h);
                        if (outLen < 20)
                        {
                            continue;
                        }
                        Endpoint endpoint = new Endpoint();
                        endpoint.Path = path;
                        endpoint.Product = GetProductString(h);
                        endpoints.Add(endpoint);
                    }
                    finally
                    {
                        CloseHandle(h);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devs);
            }

            if (lastGoodPath != null)
            {
                endpoints.Sort(delegate(Endpoint a, Endpoint b)
                {
                    int scoreA = string.Equals(a.Path, lastGoodPath, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    int scoreB = string.Equals(b.Path, lastGoodPath, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    return scoreA.CompareTo(scoreB);
                });
            }
            return endpoints;
        }

        private static IntPtr OpenHandle(string path)
        {
            return CreateFile(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        }

        private static int GetOutLength(IntPtr h)
        {
            IntPtr pre;
            if (!HidD_GetPreparsedData(h, out pre))
            {
                return 0;
            }
            HidpCaps caps = new HidpCaps();
            int rc = HidP_GetCaps(pre, ref caps);
            HidD_FreePreparsedData(pre);
            if (rc != 0x00110000 || caps.UsagePage != 0xFF00)
            {
                return 0;
            }
            return caps.OutputReportByteLength;
        }

        /// <summary>
        /// 发送一条 HID++ 2.0 长报文（report ID 0x11）并等待应答。
        /// </summary>
        private static byte[] Transfer(IntPtr h, int length, int devIndex, int feature, int function, byte[] parameters, int timeoutMs, out string error)
        {
            error = null;

            byte[] message = new byte[length];
            message[0] = 0x11;
            message[1] = (byte)devIndex;
            message[2] = (byte)feature;
            message[3] = (byte)(function << 4);
            if (parameters != null)
            {
                for (int k = 0; k < parameters.Length && k + 4 < length; k++)
                {
                    message[4 + k] = parameters[k];
                }
            }

            // 先清掉路上残余的通知报文，避免把旧数据当成这次请求的应答。
            byte[] drain = new byte[128];
            uint drained;
            Task<bool> drainTask = Task.Run(() => ReadFile(h, drain, 128, out drained, IntPtr.Zero));
            if (!drainTask.Wait(150))
            {
                CancelIoEx(h, IntPtr.Zero);
                try { drainTask.Wait(300); }
                catch (Exception) { }
            }

            uint written;
            if (!WriteFile(h, message, (uint)message.Length, out written, IntPtr.Zero))
            {
                error = "写入失败 (" + Marshal.GetLastWin32Error() + ")";
                return null;
            }

            byte[] buffer = new byte[128];
            uint read = 0;
            Task<bool> readTask = Task.Run(() => ReadFile(h, buffer, 128, out read, IntPtr.Zero));
            if (!readTask.Wait(timeoutMs))
            {
                CancelIoEx(h, IntPtr.Zero);
                try { readTask.Wait(300); }
                catch (Exception) { }
                error = "设备无响应";
                return null;
            }
            if (!readTask.Result)
            {
                error = "读取失败 (" + Marshal.GetLastWin32Error() + ")";
                return null;
            }
            byte[] result = new byte[read];
            Array.Copy(buffer, result, (int)read);
            return result;
        }

        /// <summary>
        /// 读取设备的真实型号名（HID++ 2.0 DEVICE_NAME 0x0005，分段取回）。
        /// 读不到就返回空串，由调用方回退到接收器产品名。
        /// </summary>
        private static string TryGetDeviceName(IntPtr h, int outLen, int devIndex)
        {
            string error;
            byte[] featureReply = Transfer(h, outLen, devIndex, 0x00, 0x00, new byte[] { 0x00, 0x05 }, ProbeTimeoutMs, out error);
            int featureIndex = (featureReply != null && featureReply.Length > 4) ? featureReply[4] : 0;
            if (featureIndex == 0)
            {
                return "";
            }

            byte[] countReply = Transfer(h, outLen, devIndex, featureIndex, 0x00, null, ProbeTimeoutMs, out error);
            if (countReply == null || countReply.Length < 5)
            {
                return "";
            }
            int chunks = countReply[4];

            StringBuilder builder = new StringBuilder();
            for (int chunk = 0; chunk < chunks && chunk < 8; chunk++)
            {
                byte[] reply = Transfer(h, outLen, devIndex, featureIndex, 0x01, new byte[] { (byte)chunk }, ProbeTimeoutMs, out error);
                if (reply == null)
                {
                    break;
                }
                StringBuilder piece = new StringBuilder();
                bool endOfString = false;
                for (int i = 4; i < reply.Length; i++)
                {
                    if (reply[i] == 0x00)
                    {
                        endOfString = true;
                        break;
                    }
                    piece.Append((char)reply[i]);
                }
                // 部分固件会把上一段应答重复回来，跳过已包含的片段。
                if (piece.Length > 0 && builder.ToString().IndexOf(piece.ToString(), StringComparison.Ordinal) >= 0)
                {
                    if (endOfString)
                    {
                        break;
                    }
                    continue;
                }
                builder.Append(piece);
                if (endOfString)
                {
                    break;
                }
            }
            return builder.ToString().Trim();
        }

        private static string ResolveDeviceName(IntPtr h, int outLen, int devIndex, string receiverProduct)
        {
            string name = TryGetDeviceName(h, outLen, devIndex);
            if (name.Length == 0)
            {
                name = receiverProduct;
            }
            string lower = name.ToLowerInvariant();
            if (name.Length == 0 || lower.IndexOf("receiver") >= 0 || lower.IndexOf("接收器") >= 0)
            {
                return "罗技无线设备";
            }
            return name;
        }

        /// <summary>
        /// 在接收器的设备槽位上找支持电池特性的设备，并读回电量。
        /// </summary>
        public static BatteryInfo Read()
        {
            BatteryInfo info = new BatteryInfo();
            List<Endpoint> endpoints = FindEndpoints();
            if (endpoints.Count == 0)
            {
                info.Error = "未找到罗技接收器";
                return info;
            }

            string lastError = "设备无响应";
            foreach (Endpoint endpoint in endpoints)
            {
                IntPtr h = OpenHandle(endpoint.Path);
                if (h.ToInt64() == -1L)
                {
                    lastError = "接收器打开失败";
                    continue;
                }
                try
                {
                    int outLen = GetOutLength(h);
                    if (outLen < 20)
                    {
                        continue;
                    }

                    // 接收器上每个已配对设备占用一个槽位，逐个探测。
                    for (int devIndex = 1; devIndex <= 6; devIndex++)
                    {
                        string error;
                        byte[] reply = Transfer(h, outLen, devIndex, 0x00, 0x00, new byte[] { 0x10, 0x04 }, ProbeTimeoutMs, out error);
                        int featureIndex = (reply != null && reply.Length > 4) ? reply[4] : 0;
                        if (featureIndex == 0)
                        {
                            continue;
                        }

                        byte[] status = Transfer(h, outLen, devIndex, featureIndex, 0x01, null, ReadTimeoutMs, out error);
                        if (status != null && status.Length >= 8)
                        {
                            info.Ok = true;
                            info.Soc = status[4];
                            info.LevelFlags = status[5];
                            info.Charging = status[6];
                            info.ExternalPower = status[7];
                            info.DeviceName = ResolveDeviceName(h, outLen, devIndex, endpoint.Product);
                            lastGoodPath = endpoint.Path;
                            return info;
                        }
                        lastError = error != null ? error : "电量读取失败";
                    }
                }
                finally
                {
                    CloseHandle(h);
                }
            }

            info.Error = lastError;
            return info;
        }
    }

    internal sealed class TrayApp : Form
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "LogiBatteryTray";
        private const string LegacyRunValueName = "GPro2BatteryTray";

        private readonly NotifyIcon trayIcon;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem statusItem;
        private readonly ToolStripMenuItem refreshItem;
        private readonly ToolStripMenuItem autostartItem;
        private readonly ToolStripMenuItem exitItem;
        private readonly System.Windows.Forms.Timer timer;
        private Icon currentIcon;
        private bool busy;
        private int lastLowBucket = -1;
        private string deviceName = "罗技无线鼠标";

        public TrayApp()
        {
            Text = "罗技无线设备电量";
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            Opacity = 0;
            FormBorderStyle = FormBorderStyle.None;
            Width = 1;
            Height = 1;

            statusItem = new ToolStripMenuItem("正在读取…");
            statusItem.Enabled = false;

            refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { RefreshNow(true); };

            autostartItem = new ToolStripMenuItem("开机自动启动");
            autostartItem.Click += delegate { ToggleAutostart(); };

            exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Close(); };

            menu = new ContextMenuStrip();
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(refreshItem);
            menu.Items.Add(autostartItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            trayIcon = new NotifyIcon();
            trayIcon.Text = "读取中…";
            trayIcon.ContextMenuStrip = menu;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += delegate { RefreshNow(true); };
            SetIcon(null);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 60000;
            timer.Tick += delegate { RefreshNow(false); };
            timer.Start();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            MigrateLegacyAutostart();
            UpdateAutostartState();

            RefreshNow(true);
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                RefreshNow(false);
            }
        }

        private void RefreshNow(bool showBalloonOnFailure)
        {
            if (busy)
            {
                return;
            }
            busy = true;
            Thread worker = new Thread(delegate()
            {
                BatteryInfo info;
                try
                {
                    info = Hidpp.Read();
                }
                catch (Exception ex)
                {
                    info = new BatteryInfo();
                    info.Error = ex.Message;
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate { ApplyResult(info, showBalloonOnFailure); });
                }
                catch (Exception) { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void ApplyResult(BatteryInfo info, bool showBalloonOnFailure)
        {
            busy = false;

            if (info.Ok)
            {
                deviceName = info.DeviceName;
                SetIcon(info.Soc);
                string state = DescribeState(info);
                trayIcon.Text = Limit(deviceName + " · " + info.Soc + "% · " + state);
                statusItem.Text = deviceName + " · 电量 " + info.Soc + "%";
                if (info.Soc <= 20 && lastLowBucket != info.Soc / 5)
                {
                    lastLowBucket = info.Soc / 5;
                    trayIcon.ShowBalloonTip(4000, deviceName + " 电量偏低", "当前 " + info.Soc + "%，建议尽快充电。", ToolTipIcon.Warning);
                }
            }
            else
            {
                SetIcon(null);
                trayIcon.Text = Limit("未读到电量 · " + info.Error);
                statusItem.Text = "未读到电量：" + info.Error;
                if (showBalloonOnFailure)
                {
                    trayIcon.ShowBalloonTip(3000, "读不到电量", info.Error + "。动一下鼠标再试。", ToolTipIcon.Info);
                }
            }
        }

        private static string DescribeState(BatteryInfo info)
        {
            if (info.Charging >= 1)
            {
                return info.Soc >= 100 ? "已充满" : "充电中";
            }
            if (info.ExternalPower >= 1)
            {
                return "已接电源";
            }
            if (info.Soc <= 20)
            {
                return "建议充电";
            }
            return "使用中";
        }

        private static string Limit(string text)
        {
            // NotifyIcon.Text 上限 63 个字符
            return text.Length <= 63 ? text : text.Substring(0, 63);
        }

        private void SetIcon(int? soc)
        {
            Icon next = BuildIcon(soc);
            trayIcon.Icon = next;
            if (currentIcon != null)
            {
                currentIcon.Dispose();
            }
            currentIcon = next;
        }

        private static Icon BuildIcon(int? soc)
        {
            Color color;
            if (!soc.HasValue)
            {
                color = Color.FromArgb(150, 150, 150);
            }
            else if (soc.Value <= 20)
            {
                color = Color.FromArgb(229, 72, 77);
            }
            else if (soc.Value <= 45)
            {
                color = Color.FromArgb(245, 166, 35);
            }
            else
            {
                color = Color.FromArgb(51, 199, 89);
            }

            Bitmap bitmap = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (Pen pen = new Pen(color, 3f))
                {
                    g.DrawRectangle(pen, 3, 9, 21, 14);
                }
                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.FillRectangle(brush, 25, 12, 4, 8);
                }

                if (soc.HasValue)
                {
                    int width = (int)Math.Round(17.0 * Math.Max(0, Math.Min(100, soc.Value)) / 100.0);
                    if (width > 0)
                    {
                        using (SolidBrush fill = new SolidBrush(color))
                        {
                            g.FillRectangle(fill, 5, 11, width, 10);
                        }
                    }
                }
                else
                {
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(120, color)))
                    {
                        g.FillRectangle(fill, 5, 11, 17, 10);
                    }
                }
            }
            Icon icon = Icon.FromHandle(bitmap.GetHicon());
            bitmap.Dispose();
            return icon;
        }

        private void ToggleAutostart()
        {
            bool enabled = IsAutostartEnabled();
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return;
                }
                if (enabled)
                {
                    key.DeleteValue(RunValueName, false);
                }
                else
                {
                    key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                }
            }
            UpdateAutostartState();
        }

        private void MigrateLegacyAutostart()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return;
                }
                if (key.GetValue(LegacyRunValueName) != null)
                {
                    if (key.GetValue(RunValueName) == null)
                    {
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                    }
                    key.DeleteValue(LegacyRunValueName, false);
                }
            }
        }

        private void UpdateAutostartState()
        {
            autostartItem.Checked = IsAutostartEnabled();
        }

        private static bool IsAutostartEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
            {
                if (key == null)
                {
                    return false;
                }
                return key.GetValue(RunValueName) != null;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            trayIcon.Visible = false;
            trayIcon.Dispose();
            base.OnFormClosing(e);
        }
    }
}
