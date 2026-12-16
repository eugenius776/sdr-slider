// SDR Slider - a small taskbar slider for Windows' "SDR content brightness" (HDR mode).
// Builds with the C# compiler that ships with Windows (see build.cmd).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("SDR Slider")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace SdrSlider
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (Mutex mutex = new Mutex(true, "SdrSlider.SingleInstance", out first))
            {
                if (!first) return;
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } // per-monitor v2
                catch (EntryPointNotFoundException) { }
                Application.EnableVisualStyles();
                using (SliderForm form = new SliderForm()) Application.Run(form);
            }
        }
    }

    // ---------------------------------------------------------------- display
    class HdrDisplay
    {
        public Native.LUID Adapter;
        public uint SourceId;
        public uint TargetId;
    }

    static class Hdr
    {
        const double MinNits = 80, MaxNits = 480; // range of the slider in Windows Settings

        public static List<HdrDisplay> FindActive()
        {
            List<HdrDisplay> result = new List<HdrDisplay>();
            uint pathCount, modeCount;
            const uint ActivePaths = 2;
            if (Native.GetDisplayConfigBufferSizes(ActivePaths, out pathCount, out modeCount) != 0) return result;
            Native.PATH_INFO[] paths = new Native.PATH_INFO[pathCount];
            Native.MODE_INFO[] modes = new Native.MODE_INFO[modeCount];
            if (Native.QueryDisplayConfig(ActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return result;

            for (int i = 0; i < pathCount; i++)
            {
                if (!IsHdrOn(paths[i].targetAdapter, paths[i].targetId)) continue;
                HdrDisplay d = new HdrDisplay();
                d.Adapter = paths[i].targetAdapter;
                d.SourceId = paths[i].sourceId;
                d.TargetId = paths[i].targetId;
                result.Add(d);
            }
            return result;
        }

        static bool IsHdrOn(Native.LUID adapter, uint target)
        {
            // Windows 11 24H2 and later can tell HDR apart from automatic color management.
            Native.COLOR_INFO_2 v2 = new Native.COLOR_INFO_2();
            v2.header = Native.Header(15, Marshal.SizeOf(typeof(Native.COLOR_INFO_2)), adapter, target);
            if (Native.DisplayConfigGetDeviceInfo(ref v2) == 0) return v2.activeColorMode == 2;

            Native.COLOR_INFO v1 = new Native.COLOR_INFO();
            v1.header = Native.Header(9, Marshal.SizeOf(typeof(Native.COLOR_INFO)), adapter, target);
            if (Native.DisplayConfigGetDeviceInfo(ref v1) != 0) return false;
            return (v1.value & 2) != 0 && (v1.value & 4) == 0;
        }

        // Returns 0-100, or -1 when it cannot be read.
        public static int Read(HdrDisplay d)
        {
            Native.WHITE_LEVEL w = new Native.WHITE_LEVEL();
            w.header = Native.Header(11, Marshal.SizeOf(typeof(Native.WHITE_LEVEL)), d.Adapter, d.TargetId);
            if (Native.DisplayConfigGetDeviceInfo(ref w) != 0) return -1;
            double nits = w.level * 80.0 / 1000.0;
            int percent = (int)Math.Round((nits - MinNits) / (MaxNits - MinNits) * 100);
            return Math.Max(0, Math.Min(100, percent));
        }

        public static bool Write(HdrDisplay d, int percent)
        {
            double nits = MinNits + (MaxNits - MinNits) * percent / 100.0;

            // Undocumented by Microsoft: there is no public call for changing this value.
            Native.SET_WHITE_LEVEL s = new Native.SET_WHITE_LEVEL();
            s.header = Native.Header(unchecked((int)0xFFFFFFEE), Marshal.SizeOf(typeof(Native.SET_WHITE_LEVEL)), d.Adapter, d.TargetId);
            s.level = (uint)Math.Round(nits * 1000.0 / 80.0);
            s.finalValue = 1;
            if (Native.DisplayConfigSetDeviceInfo(ref s) == 0) return true;

            // Fallback: the older desktop-compositor call.
            try
            {
                IntPtr monitor = FindMonitor(d);
                return monitor != IntPtr.Zero && Native.DwmpSDRToHDRBoost(monitor, nits / 80.0) == 0;
            }
            catch (EntryPointNotFoundException) { return false; }
        }

        static IntPtr FindMonitor(HdrDisplay d)
        {
            Native.SOURCE_NAME n = new Native.SOURCE_NAME();
            n.header = Native.Header(1, Marshal.SizeOf(typeof(Native.SOURCE_NAME)), d.Adapter, d.SourceId);
            if (Native.DisplayConfigGetDeviceInfo(ref n) != 0) return IntPtr.Zero;
            foreach (Screen s in Screen.AllScreens)
            {
                if (s.DeviceName != n.name) continue;
                Native.POINT p = new Native.POINT();
                p.x = s.Bounds.Left + s.Bounds.Width / 2;
                p.y = s.Bounds.Top + s.Bounds.Height / 2;
                return Native.MonitorFromPoint(p, 2);
            }
            return IntPtr.Zero;
        }
    }

    // ---------------------------------------------------------------- drawing
    static class Painter
    {
        public const int Width = 190;      // at 100 % scaling
        public const int TrackLeft = 36;
        public const int TrackRight = 148;

        public static Bitmap Draw(int w, int h, float scale, int percent, bool enabled, bool hot, bool light, Color accent)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                // Nearly invisible, but not zero: fully transparent pixels would let clicks through.
                g.Clear(Color.FromArgb(2, 128, 128, 128));

                Color ink = light ? Color.FromArgb(26, 26, 26) : Color.White;
                int strong = enabled ? 255 : 110;
                float cy = h / 2f;

                if (hot)
                    using (GraphicsPath p = Round(new RectangleF(1, cy - 20 * scale, w - 2, 40 * scale), 5 * scale))
                    using (Brush b = new SolidBrush(Color.FromArgb(light ? 130 : 22, 255, 255, 255)))
                        g.FillPath(b, p);

                // Sun
                float sx = 18 * scale, r = 3.6f * scale;
                using (Pen pen = new Pen(Color.FromArgb(strong, ink), 1.4f * scale))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawEllipse(pen, sx - r, cy - r, 2 * r, 2 * r);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
                        g.DrawLine(pen, sx + c * 6.2f * scale, cy + s * 6.2f * scale, sx + c * 7.8f * scale, cy + s * 7.8f * scale);
                    }
                }

                using (Font font = new Font("Segoe UI", 12 * scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Brush text = new SolidBrush(Color.FromArgb(enabled ? 255 : 150, ink)))
                using (StringFormat f = new StringFormat(StringFormatFlags.NoWrap))
                {
                    f.LineAlignment = StringAlignment.Center;
                    if (!enabled)
                    {
                        g.DrawString("HDR is off", font, text, new RectangleF(TrackLeft * scale, 0, w - TrackLeft * scale, h), f);
                        return bmp;
                    }
                    f.Alignment = StringAlignment.Far;
                    g.DrawString(percent.ToString(), font, text, new RectangleF((TrackRight + 4) * scale, 0, w - (TrackRight + 12) * scale, h), f);
                }

                // Track and knob
                float x0 = TrackLeft * scale, x1 = TrackRight * scale, t = 4 * scale;
                float kx = x0 + (x1 - x0) * percent / 100f;
                using (GraphicsPath p = Round(new RectangleF(x0, cy - t / 2, x1 - x0, t), t / 2))
                using (Brush b = new SolidBrush(Color.FromArgb(light ? 110 : 130, ink)))
                    g.FillPath(b, p);
                using (Brush b = new SolidBrush(accent))
                {
                    if (kx - x0 > t)
                        using (GraphicsPath p = Round(new RectangleF(x0, cy - t / 2, kx - x0, t), t / 2))
                            g.FillPath(b, p);
                    float outer = 8 * scale, inner = (hot ? 5.5f : 4.5f) * scale;
                    using (Brush ring = new SolidBrush(light ? Color.White : Color.FromArgb(69, 69, 69)))
                        g.FillEllipse(ring, kx - outer, cy - outer, 2 * outer, 2 * outer);
                    using (Pen edge = new Pen(Color.FromArgb(60, 0, 0, 0), 1))
                        g.DrawEllipse(edge, kx - outer, cy - outer, 2 * outer, 2 * outer);
                    g.FillEllipse(b, kx - inner, cy - inner, 2 * inner, 2 * inner);
                }
            }
            return bmp;
        }

        static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ---------------------------------------------------------------- window
    class SliderForm : Form
    {
        const string SettingsKey = @"Software\SdrSlider";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "SdrSlider";

        readonly System.Windows.Forms.Timer layoutTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer applyTimer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem autoStart = new ToolStripMenuItem("Start with Windows");
        readonly Native.WinEventProc hookProc;   // field keeps the callback alive
        IntPtr hook;

        List<HdrDisplay> displays = new List<HdrDisplay>();
        int percent;
        int pending = -1;
        int ticks;
        bool hot, sliding, moving, shown;
        int moveStartX, moveStartOffset;
        int offset;                              // distance from the notification area, 100 % scaling
        float scale = 1;
        Rectangle bounds;
        bool light;
        Color accent = Color.FromArgb(76, 194, 255);

        public SliderForm()
        {
            Text = "SDR Slider";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Location = new Point(-32000, -32000);

            offset = ReadInt(SettingsKey, "Offset", 0);

            autoStart.Click += delegate { ToggleAutoStart(); };
            menu.Items.Add(autoStart);
            menu.Items.Add("Reset position", null, delegate { offset = 0; SaveOffset(); UpdateLayoutNow(true); });
            menu.Items.Add("Open HDR settings", null, delegate
            {
                try { System.Diagnostics.Process.Start("ms-settings:display-hdr"); } catch (Exception) { }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            menu.Opening += delegate { autoStart.Checked = IsAutoStart(); };

            layoutTimer.Interval = 200;
            layoutTimer.Tick += delegate
            {
                ticks++;
                bool changed = ticks % 10 == 0 && RefreshState();
                UpdateLayoutNow(changed);
            };
            applyTimer.Interval = 30;
            applyTimer.Tick += delegate { ApplyPending(); };
            hookProc = delegate { UpdateLayoutNow(false); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x00080000 | 0x08000000 | 0x00000080 | 0x00000008; // layered, no-activate, tool window, topmost
                return p;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            shown = true;
            hook = Native.SetWinEventHook(3, 3, IntPtr.Zero, hookProc, 0, 0, 0); // foreground window changed
            RefreshState();
            UpdateLayoutNow(true);
            layoutTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            layoutTimer.Stop();
            ApplyPending();
            if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
        }

        // ---- state

        bool RefreshState()
        {
            if (sliding || pending >= 0) return false;
            bool wasOn = displays.Count > 0, oldLight = light;
            int oldPercent = percent;
            Color oldAccent = accent;

            displays = Hdr.FindActive();
            if (displays.Count > 0)
            {
                int v = Hdr.Read(displays[0]);
                if (v >= 0) percent = v;
            }
            light = ReadInt(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) == 1;
            int abgr = ReadInt(@"Software\Microsoft\Windows\DWM", "AccentColor", 0);
            if (abgr != 0)
            {
                Color c = Color.FromArgb(abgr & 255, (abgr >> 8) & 255, (abgr >> 16) & 255);
                // Windows brightens the accent on dark backgrounds.
                accent = light ? c : Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2);
            }
            return wasOn != (displays.Count > 0) || oldPercent != percent || oldLight != light || oldAccent != accent;
        }

        void SetPercent(int value)
        {
            value = Math.Max(0, Math.Min(100, value));
            if (displays.Count == 0 || value == percent) return;
            percent = value;
            pending = value;
            if (!applyTimer.Enabled) applyTimer.Start(); // at most one change every 30 ms
            Render();
        }

        void ApplyPending()
        {
            applyTimer.Stop();
            if (pending < 0) return;
            int value = pending;
            pending = -1;
            foreach (HdrDisplay d in displays) Hdr.Write(d, value);
        }

        // ---- placement

        void UpdateLayoutNow(bool redraw)
        {
            if (!shown || IsDisposed) return;
            IntPtr bar = Native.FindWindow("Shell_TrayWnd", null);
            Native.RECT b;
            if (bar == IntPtr.Zero || !Native.IsWindowVisible(bar) || !Native.GetWindowRect(bar, out b)) { Hide(true); return; }

            Rectangle barRect = Rectangle.FromLTRB(b.left, b.top, b.right, b.bottom);
            Rectangle screen = Screen.FromRectangle(barRect).Bounds;
            Rectangle visible = Rectangle.Intersect(barRect, screen);
            bool autoHidden = visible.Height < barRect.Height / 2;
            bool vertical = barRect.Height > barRect.Width;
            if (autoHidden || vertical || FullScreenAppInFront(screen)) { Hide(true); return; }

            float newScale = 1;
            try { uint dpi = Native.GetDpiForWindow(bar); if (dpi > 0) newScale = dpi / 96f; }
            catch (EntryPointNotFoundException) { }

            int trayLeft = barRect.Right - (int)(300 * newScale);
            IntPtr tray = Native.FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            Native.RECT t;
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out t) && t.left > barRect.Left + barRect.Width / 3 && t.left < barRect.Right)
                trayLeft = t.left;

            int w = (int)(Painter.Width * newScale);
            int x = trayLeft - (int)(6 * newScale) - w - (int)(offset * newScale);
            x = Math.Max(barRect.Left, Math.Min(barRect.Right - w, x));
            Rectangle target = new Rectangle(x, barRect.Top, w, barRect.Height);

            if (redraw || target != bounds || newScale != scale || !Visible)
            {
                scale = newScale;
                bounds = target;
                Hide(false);
                Render();
            }
            if (IsAbove(bar, Handle))
                Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // topmost; keep size, position, focus
        }

        void Hide(bool hide)
        {
            if (hide && Visible && !sliding && !moving) Visible = false;
            else if (!hide && !Visible) Visible = true;
        }

        static bool IsAbove(IntPtr candidate, IntPtr window)
        {
            IntPtr h = window;
            for (int i = 0; i < 2000; i++)
            {
                h = Native.GetWindow(h, 3); // next window towards the top
                if (h == IntPtr.Zero) return false;
                if (h == candidate) return true;
            }
            return false;
        }

        static bool FullScreenAppInFront(Rectangle screen)
        {
            IntPtr fg = Native.GetForegroundWindow();
            Native.RECT r;
            if (fg == IntPtr.Zero || !Native.GetWindowRect(fg, out r)) return false;
            if (r.left > screen.Left || r.top > screen.Top || r.right < screen.Right || r.bottom < screen.Bottom) return false;
            StringBuilder name = new StringBuilder(256);
            Native.GetClassName(fg, name, name.Capacity);
            switch (name.ToString()) // desktop, Start, search and task view also span the screen
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Windows.UI.Core.CoreWindow":
                case "XamlExplorerHostIslandWindow":
                    return false;
            }
            return true;
        }

        void Render()
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (Bitmap bmp = Painter.Draw(bounds.Width, bounds.Height, scale, percent, displays.Count > 0, hot || sliding, light, accent))
            {
                IntPtr screenDc = Native.GetDC(IntPtr.Zero);
                IntPtr memDc = Native.CreateCompatibleDC(screenDc);
                IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                IntPtr old = Native.SelectObject(memDc, hBmp);
                try
                {
                    Native.POINT dst = new Native.POINT(); dst.x = bounds.X; dst.y = bounds.Y;
                    Native.SIZE size = new Native.SIZE(); size.cx = bounds.Width; size.cy = bounds.Height;
                    Native.POINT src = new Native.POINT();
                    Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                    blend.SourceConstantAlpha = 255;
                    blend.AlphaFormat = 1;
                    Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
                }
                finally
                {
                    Native.SelectObject(memDc, old);
                    Native.DeleteObject(hBmp);
                    Native.DeleteDC(memDc);
                    Native.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        // ---- mouse

        int PercentAt(int x)
        {
            float x0 = Painter.TrackLeft * scale, x1 = Painter.TrackRight * scale;
            return (int)Math.Round((x - x0) / (x1 - x0) * 100);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.X < (Painter.TrackLeft - 8) * scale)
            {
                moving = true;
                moveStartX = Cursor.Position.X;
                moveStartOffset = offset;
                Cursor = Cursors.SizeWE;
            }
            else if (displays.Count > 0)
            {
                sliding = true;
                SetPercent(PercentAt(e.X));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sliding) SetPercent(PercentAt(e.X));
            else if (moving)
            {
                offset = moveStartOffset + (int)((moveStartX - Cursor.Position.X) / scale);
                UpdateLayoutNow(false);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                Native.SetForegroundWindow(Handle); // so that the menu closes when you click elsewhere
                menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveRight);
            }
            EndDrag();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) EndDrag();
        }

        void EndDrag()
        {
            if (moving) { moving = false; Cursor = Cursors.Default; SaveOffset(); }
            if (sliding) { sliding = false; ApplyPending(); Render(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            SetPercent(percent + Math.Sign(e.Delta) * 2);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Render(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Render(); }

        // ---- settings

        static int ReadInt(string key, string name, int fallback)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
            {
                object v = k == null ? null : k.GetValue(name);
                return v is int ? (int)v : fallback;
            }
        }

        void SaveOffset()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("Offset", offset, RegistryValueKind.DWord);
        }

        static string RunCommand { get { return "\"" + Application.ExecutablePath + "\""; } }

        static bool IsAutoStart()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && string.Equals(k.GetValue(RunName) as string, RunCommand, StringComparison.OrdinalIgnoreCase);
        }

        static void ToggleAutoStart()
        {
            bool on = IsAutoStart();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.DeleteValue(RunName, false);
                else k.SetValue(RunName, RunCommand);
            }
        }
    }

    // ---------------------------------------------------------------- Windows API
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint low; public int high; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_INFO // 72 bytes
        {
            public LUID sourceAdapter; public uint sourceId, sourceMode, sourceStatus;
            public LUID targetAdapter; public uint targetId, targetMode, technology, rotation, scaling;
            public uint refreshNumerator, refreshDenominator, scanLine; public int available; public uint targetStatus;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        public struct MODE_INFO { public uint type, id; public LUID adapter; }

        [StructLayout(LayoutKind.Sequential)] public struct HEADER { public int type; public int size; public LUID adapter; public uint id; }
        [StructLayout(LayoutKind.Sequential)] public struct COLOR_INFO { public HEADER header; public uint value, encoding, bits; }
        [StructLayout(LayoutKind.Sequential)] public struct COLOR_INFO_2 { public HEADER header; public uint value, encoding, bits, activeColorMode; }
        [StructLayout(LayoutKind.Sequential)] public struct WHITE_LEVEL { public HEADER header; public uint level; }
        [StructLayout(LayoutKind.Sequential)] public struct SET_WHITE_LEVEL { public HEADER header; public uint level; public byte finalValue; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SOURCE_NAME { public HEADER header; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name; }

        public static HEADER Header(int type, int size, LUID adapter, uint id)
        {
            HEADER h = new HEADER(); h.type = type; h.size = size; h.adapter = adapter; h.id = id; return h;
        }

        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PATH_INFO[] paths, ref uint modeCount, [Out] MODE_INFO[] modes, IntPtr topology);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO info);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO_2 info);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref WHITE_LEVEL info);
        [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME info);
        [DllImport("user32.dll")] public static extern int DisplayConfigSetDeviceInfo(ref SET_WHITE_LEVEL info);
        [DllImport("dwmapi.dll", EntryPoint = "#171")] public static extern int DwmpSDRToHDRBoost(IntPtr monitor, double boost);

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref POINT dst, ref SIZE size, IntPtr srcDc, ref POINT src, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    }
}
