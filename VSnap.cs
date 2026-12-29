// VSnap - top/bottom window snapping for vertical monitors on Windows 10.
// Sleeps until Windows reports that a window drag started; no polling while idle.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [STAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "VSnap_single_instance", out first))
        {
            if (!first) return;
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            using (var app = new Snapper()) Application.Run(app);
        }
    }
}

enum Zone { None, Top, Bottom, Full }

class Snapper : ApplicationContext
{
    const int EdgePx = 30;      // how close to the side/bottom edge the cursor must be
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Native.WinEventProc hookProc;   // field keeps the callback alive
    readonly IntPtr hook;
    readonly NotifyIcon tray;
    readonly Overlay overlay = new Overlay();
    readonly System.Windows.Forms.Timer dragTimer = new System.Windows.Forms.Timer { Interval = 15 };
    readonly System.Windows.Forms.Timer dropTimer = new System.Windows.Forms.Timer { Interval = 40 };
    bool clipped;
    Point lastCursor;

    IntPtr dragged;
    Native.RECT lastRect;
    bool isMove;
    Zone zone;
    Rectangle work;
    Picker picker;

    public Snapper()
    {
        dragTimer.Tick += delegate { TrackDrag(); };
        dropTimer.Tick += delegate { dropTimer.Stop(); Drop(); };


        var startup = new MenuItem("Start with Windows") { Checked = IsAutoStart() };
        startup.Click += delegate { SetAutoStart(!startup.Checked); startup.Checked = IsAutoStart(); };
        tray = new NotifyIcon
        {
            Text = "VSnap - drag to the side of a vertical monitor",
            Icon = MakeIcon(),
            ContextMenu = new ContextMenu(new[] { startup, new MenuItem("Exit", delegate { ExitThread(); }) }),
            Visible = true
        };

        hookProc = OnWinEvent;
        hook = Native.SetWinEventHook(Native.EVENT_MOVESIZESTART, Native.EVENT_MOVESIZEEND, IntPtr.Zero,
            hookProc, 0, 0, Native.WINEVENT_SKIPOWNPROCESS);
        if (hook == IntPtr.Zero) throw new InvalidOperationException("Could not listen for window drags.");
    }

    void OnWinEvent(IntPtr h, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || idObject != 0) return;
        if (ev == Native.EVENT_MOVESIZESTART)
        {
            ClosePicker();
            dropTimer.Stop();
            dragged = hwnd;
            isMove = false;
            zone = Zone.None;
            Native.GetWindowRect(hwnd, out lastRect);
            Point p;
            Native.GetCursorPos(out p);
            AvoidNativeSnap(ref p);
            dragTimer.Start();
        }
        else if (hwnd == dragged)
        {
            dragTimer.Stop();
            TrackDrag();
            overlay.Hide();
            Unclip();
            // A button still held means the drag was cancelled with Esc.
            bool cancelled = Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0;
            if (zone != Zone.None && !cancelled) dropTimer.Start();
        }
    }

    void TrackDrag()
    {
        if (!Native.IsWindow(dragged)) { dragTimer.Stop(); overlay.Hide(); Unclip(); return; }

        // A move changes position but not size; a resize never does that.
        Native.RECT r;
        Native.GetWindowRect(dragged, out r);
        if (r.Width == lastRect.Width && r.Height == lastRect.Height && (r.Left != lastRect.Left || r.Top != lastRect.Top))
            isMove = true;
        lastRect = r;

        Point p;
        Native.GetCursorPos(out p);
        AvoidNativeSnap(ref p);
        if (!isMove) return;

        var mi = Native.MonitorInfo(p);
        Rectangle mon = mi.rcMonitor.ToRectangle();
        work = mi.rcWork.ToRectangle();
        bool vertical = mon.Height > mon.Width;

        zone = !vertical ? Zone.None
            : p.Y <= mon.Top + 2 ? Zone.Full
            : p.Y >= work.Bottom - EdgePx ? Zone.Bottom
            : p.X < mon.Left + EdgePx || p.X >= mon.Right - EdgePx
                ? (p.Y < work.Top + work.Height / 2 ? Zone.Top : Zone.Bottom)
            : Zone.None;

        if (zone == Zone.None) overlay.Hide();
        else overlay.ShowAt(ZoneRect(zone));
    }

    Rectangle ZoneRect(Zone z)
    {
        int half = work.Height / 2;
        if (z == Zone.Top) return new Rectangle(work.X, work.Y, work.Width, half);
        if (z == Zone.Bottom) return new Rectangle(work.X, work.Y + half, work.Width, work.Height - half);
        return work;
    }

    void Drop()
    {
        if (!Native.IsWindow(dragged)) return;
        if (zone == Zone.Full) { Native.ShowWindowAsync(dragged, Native.SW_MAXIMIZE); return; }

        WindowTools.Place(dragged, ZoneRect(zone));
        Rectangle other = ZoneRect(zone == Zone.Top ? Zone.Bottom : Zone.Top);
        List<IntPtr> windows = WindowTools.ListWindows(dragged);
        if (windows.Count == 0 || WindowTools.IsFilled(windows, other)) return;

        picker = new Picker(windows, other);
        picker.FormClosed += delegate { picker = null; };
        picker.Show();
    }

    void ClosePicker() { if (picker != null) picker.Close(); }

    // Windows' own left/right snap only fires when the cursor touches the outermost pixel column,
    // so during a drag the cursor is kept one pixel short of the outer sides of vertical monitors.
    void AvoidNativeSnap(ref Point p)
    {
        Rectangle all = SystemInformation.VirtualScreen;
        Rectangle mon = Native.MonitorInfo(p).rcMonitor.ToRectangle();
        int left = all.Left, right = all.Right;
        if (IsVertical(new Point(all.Left, p.Y))) left++;
        if (IsVertical(new Point(all.Right - 1, p.Y))) right--;
        if (mon.Height > mon.Width)
        {
            bool openLeft = Native.MonitorFromPoint(new Point(mon.Left - 1, p.Y), 0) != IntPtr.Zero;
            bool openRight = Native.MonitorFromPoint(new Point(mon.Right, p.Y), 0) != IntPtr.Zero;
            if (!openLeft) left = mon.Left + 1;
            if (!openRight) right = mon.Right - 1;

            // A side shared with another monitor must stay crossable, so only step off it when the
            // cursor rests there. Windows lets go of its snap about 20 px away.
            if (p == lastCursor && openLeft && p.X == mon.Left) { p.X += 20; Native.SetCursorPos(p.X, p.Y); }
            else if (p == lastCursor && openRight && p.X == mon.Right - 1) { p.X -= 20; Native.SetCursorPos(p.X, p.Y); }
        }
        lastCursor = p;
        var clip = new Native.RECT(left, all.Top, right - left, all.Height);
        Native.ClipCursor(ref clip);
        clipped = true;
    }

    static bool IsVertical(Point p)
    {
        Native.RECT m = Native.MonitorInfo(p).rcMonitor;
        return m.Height > m.Width;
    }
    void Unclip()
    {
        if (clipped) Native.ClipCursor(IntPtr.Zero);
        clipped = false;
    }
    static string ExeCommand { get { return "\"" + Application.ExecutablePath + "\""; } }

    static bool IsAutoStart()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && string.Equals(k.GetValue("VSnap") as string, ExeCommand, StringComparison.OrdinalIgnoreCase);
    }

    static void SetAutoStart(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue("VSnap", ExeCommand);
            else k.DeleteValue("VSnap", false);
        }
    }

    static Icon MakeIcon()
    {
        using (var b = new Bitmap(16, 16))
        {
            using (var g = Graphics.FromImage(b))
            {
                g.FillRectangle(Brushes.White, 3, 0, 10, 7);
                g.FillRectangle(Brushes.DeepSkyBlue, 3, 9, 10, 7);
            }
            return Icon.FromHandle(b.GetHicon());
        }
    }

    protected override void ExitThreadCore()
    {
        Native.UnhookWinEvent(hook);
        dragTimer.Stop();
        dropTimer.Stop();
        Unclip();
        ClosePicker();
        tray.Dispose();
        overlay.Dispose();
        base.ExitThreadCore();
    }
}

// Translucent, click-through preview of where the window will land.
class Overlay : Form
{
    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.DeepSkyBlue;
        Opacity = 0.3;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    public void ShowAt(Rectangle r)
    {
        if (Bounds != r) Bounds = r;
        if (!Visible) Show();
    }
}

// Fills the free half with live previews; click one to put it there.
class Picker : Form
{
    class Item { public IntPtr Hwnd, Thumb; public Rectangle Cell; public string Title; public Icon Icon; }

    readonly List<Item> items = new List<Item>();
    readonly Rectangle area;
    readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 50 };
    readonly IntPtr foreground;
    readonly int caption;
    Item hot;
    bool escHotkey;

    public Picker(List<IntPtr> windows, Rectangle target)
    {
        area = target;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = target;
        BackColor = Color.FromArgb(32, 32, 36);
        DoubleBuffered = true;
        Font = new Font("Segoe UI", 9f);
        caption = Font.Height + 14;

        foreach (IntPtr h in windows)
            items.Add(new Item { Hwnd = h, Title = WindowTools.Title(h), Icon = WindowTools.GetIcon(h) });
        Arrange();
        foreground = Native.GetForegroundWindow();
        watch.Tick += delegate { CheckDismiss(); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = area;
        foreach (Item it in items)
        {
            if (Native.IsIconic(it.Hwnd)) continue;     // minimised windows have no live picture
            IntPtr thumb;
            Size src;
            if (Native.DwmRegisterThumbnail(Handle, it.Hwnd, out thumb) != 0) continue;
            it.Thumb = thumb;
            if (Native.DwmQueryThumbnailSourceSize(thumb, out src) != 0 || src.Width < 1 || src.Height < 1) continue;
            Rectangle box = PreviewBox(it);
            double s = Math.Min(1.0, Math.Min((double)box.Width / src.Width, (double)box.Height / src.Height));
            int w = (int)(src.Width * s), h = (int)(src.Height * s);
            var p = new Native.THUMBPROPS
            {
                dwFlags = 1 | 8,    // destination rectangle + visible
                rcDestination = new Native.RECT(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h),
                fVisible = true
            };
            Native.DwmUpdateThumbnailProperties(thumb, ref p);
        }
        escHotkey = Native.RegisterHotKey(Handle, 1, 0, (uint)Keys.Escape);
        watch.Start();
    }

    // Small cards shaped like their windows, in centred rows; they shrink only if there are many.
    void Arrange()
    {
        const int Gap = 12;
        for (int h = 170; ; h -= 10)
        {
            var rows = new List<List<Item>>();
            int x = 0, cardH = h + caption + 8;
            foreach (Item it in items)
            {
                int w = Math.Max(150, Math.Min(320, (int)(h * WindowTools.Aspect(it.Hwnd)))) + 16;
                if (rows.Count == 0 || x + w > area.Width - 48) { rows.Add(new List<Item>()); x = 0; }
                it.Cell = new Rectangle(x, 0, w, cardH);
                x += w + Gap;
                rows[rows.Count - 1].Add(it);
            }
            int total = rows.Count * (cardH + Gap) - Gap;
            if (total > area.Height - 48 && h > 40) continue;

            int y = (area.Height - total) / 2;
            foreach (List<Item> row in rows)
            {
                int shift = (area.Width - row[row.Count - 1].Cell.Right) / 2;
                foreach (Item it in row) it.Cell.Offset(shift, y);
                y += cardH + Gap;
            }
            return;
        }
    }

    static GraphicsPath Rounded(Rectangle r, int d)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    Rectangle PreviewBox(Item it)
    {
        return new Rectangle(it.Cell.X + 8, it.Cell.Y + caption, it.Cell.Width - 16, it.Cell.Height - caption - 8);
    }

    void CheckDismiss()
    {
        bool click = Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0;
        IntPtr fg = Native.GetForegroundWindow();
        if ((click && !Bounds.Contains(Cursor.Position)) || (fg != foreground && fg != Handle && fg != IntPtr.Zero)) Close();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY) { Close(); return; }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (Item it in items)
        {
            using (var b = new SolidBrush(it == hot ? Color.FromArgb(0, 103, 160) : Color.FromArgb(50, 50, 56)))
            using (GraphicsPath path = Rounded(it.Cell, 16))
                e.Graphics.FillPath(b, path);
            int s = Font.Height;
            e.Graphics.DrawIcon(it.Icon, new Rectangle(it.Cell.X + 8, it.Cell.Y + 7, s, s));
            TextRenderer.DrawText(e.Graphics, it.Title, Font,
                new Rectangle(it.Cell.X + s + 14, it.Cell.Y, it.Cell.Width - s - 20, caption), Color.White,
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (it.Thumb == IntPtr.Zero)
            {
                Rectangle box = PreviewBox(it);
                int big = Math.Min(48, Math.Min(box.Width, box.Height));
                if (big > 0) e.Graphics.DrawIcon(it.Icon,
                    new Rectangle(box.X + (box.Width - big) / 2, box.Y + (box.Height - big) / 2, big, big));
            }
        }
    }

    Item HitTest(Point p) { return items.Find(delegate(Item i) { return i.Cell.Contains(p); }); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Item now = HitTest(e.Location);
        if (now == hot) return;
        hot = now;
        Cursor = hot == null ? Cursors.Default : Cursors.Hand;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        Item it = e.Button == MouseButtons.Left ? HitTest(e.Location) : null;
        watch.Stop();
        Hide();
        if (it != null && Native.IsWindow(it.Hwnd))
        {
            WindowTools.Place(it.Hwnd, area);
            Native.SetForegroundWindow(it.Hwnd);
        }
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        watch.Dispose();
        if (escHotkey) Native.UnregisterHotKey(Handle, 1);
        foreach (Item it in items) if (it.Thumb != IntPtr.Zero) Native.DwmUnregisterThumbnail(it.Thumb);
        base.OnFormClosed(e);
    }
}

static class WindowTools
{
    public static void Place(IntPtr h, Rectangle r)
    {
        if (Native.IsHungAppWindow(h)) return;
        if (Native.IsIconic(h) || Native.IsZoomed(h)) Native.ShowWindow(h, Native.SW_RESTORE);
        const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
        // First move gets it onto the right monitor; second compensates for the invisible resize border.
        Native.SetWindowPos(h, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, flags);
        Native.RECT w, f, c;
        if (!Native.GetWindowRect(h, out w) || Native.DwmGetWindowAttribute(h, 9, out f, 16) != 0) return;
        int left = Border(f.Left - w.Left), top = Border(f.Top - w.Top);
        int right = Border(w.Right - f.Right), bottom = Border(w.Bottom - f.Bottom);

        // Windows 10 also draws a see-through 1 px outline, which looks like a gap. Push it just outside.
        var origin = new Point();
        if (Native.GetClientRect(h, out c) && Native.ClientToScreen(h, ref origin))
        {
            if (left > 0 && origin.X > f.Left) left++;
            if (right > 0 && origin.X + c.Right < f.Right) right++;
            if (bottom > 0 && origin.Y + c.Bottom < f.Bottom) bottom++;
            if (left > 0 && origin.Y > f.Top) top++;    // the title bar's top line has it too
        }
        Native.SetWindowPos(h, IntPtr.Zero, r.X - left, r.Y - top, r.Width + left + right, r.Height + top + bottom, flags);
    }
    static int Border(int px) { return px > 0 && px < 40 ? px : 0; }

    // Same windows Alt+Tab would show, front to back.
    public static List<IntPtr> ListWindows(IntPtr except)
    {
        var list = new List<IntPtr>();
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            int cloaked;
            if (h == except || !Native.IsWindowVisible(h) || Native.GetWindow(h, 4) != IntPtr.Zero) return true;
            int ex = Native.GetWindowLong(h, -20);
            if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return true;
            if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
            if (Title(h).Length == 0 || h == Native.GetShellWindow()) return true;
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // True when the front-most window covering that half is already snapped into it.
    public static bool IsFilled(List<IntPtr> windows, Rectangle r)
    {
        var centre = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        foreach (IntPtr h in windows)
        {
            Native.RECT f;
            if (Native.IsIconic(h) || Native.DwmGetWindowAttribute(h, 9, out f, 16) != 0) continue;
            if (!f.ToRectangle().Contains(centre)) continue;
            return Math.Abs(f.Left - r.Left) < 12 && Math.Abs(f.Top - r.Top) < 12
                && Math.Abs(f.Right - r.Right) < 12 && Math.Abs(f.Bottom - r.Bottom) < 12;
        }
        return false;
    }

    public static double Aspect(IntPtr h)
    {
        Native.RECT r;
        if (Native.IsIconic(h) || !Native.GetWindowRect(h, out r) || r.Width < 1 || r.Height < 1) return 1.4;
        return (double)r.Width / r.Height;
    }

    public static string Title(IntPtr h)
    {
        var sb = new StringBuilder(256);
        Native.GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static Icon GetIcon(IntPtr h)
    {
        foreach (int kind in new[] { 1, 2, 0 })
        {
            IntPtr res;
            if (Native.SendMessageTimeout(h, 0x7F, new IntPtr(kind), IntPtr.Zero, 2, 50, out res) != IntPtr.Zero
                && res != IntPtr.Zero) return Icon.FromHandle(res);
        }
        IntPtr cls = Native.GetClassLongPtr(h, -14);
        return cls != IntPtr.Zero ? Icon.FromHandle(cls) : SystemIcons.Application;
    }
}

static class Native
{
    public const uint EVENT_MOVESIZESTART = 0x000A, EVENT_MOVESIZEEND = 0x000B, WINEVENT_SKIPOWNPROCESS = 2;
    public const uint SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
    public const int SW_MAXIMIZE = 3, SW_RESTORE = 9, WM_HOTKEY = 0x0312;
    public const int WS_EX_TOPMOST = 8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public RECT(int x, int y, int w, int h) { Left = x; Top = y; Right = x + w; Bottom = y + h; }
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
        public Rectangle ToRectangle() { return new Rectangle(Left, Top, Width, Height); }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct THUMBPROPS
    {
        public uint dwFlags; public RECT rcDestination, rcSource; public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    public delegate bool EnumProc(IntPtr hwnd, IntPtr l);

    public static MONITORINFO MonitorInfo(Point p)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        GetMonitorInfo(MonitorFromPoint(p, 2), ref mi);
        return mi;
    }

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll")] public static extern bool ClipCursor(IntPtr none);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern IntPtr GetClassLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out Size size);
    [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS p);
}
