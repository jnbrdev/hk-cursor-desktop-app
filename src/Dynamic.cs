// Dynamic mode: a click-through sprite beside the pointer that reacts to the mouse.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

/// <summary>Turns pointer positions and clicks into a state, a frame and a facing. No Windows calls.</summary>
class Brain
{
    const double Smooth = 0.06, Hold = 0.08;              // seconds
    const double StartMoving = 45, StopMoving = 18;       // pixels per second
    const double Windup = 0.02, QuickEnd = 0.055, StrikeEnd = 0.08, AttackEnd = 0.21;

    public double RunSpeed = 900;
    public string State = "idle";
    public int Frame;
    public bool FacingLeft;
    public int Swings; // attacks started

    double vx, vy, lastX, lastY, held, phase, attack = -1;
    int pending;
    bool started, vertical;

    public bool Resting { get { return State == "idle"; } }

    public void Click()
    {
        // Mid-strike clicks queue, so each one gets its own swing. The cap stops
        // swings from carrying on after the clicking has ended.
        if (attack >= 0 && attack < StrikeEnd) pending = Math.Min(2, pending + 1);
        else Swing();
    }

    void Swing() { attack = 0; Swings++; }

    public void Step(double x, double y, double dt)
    {
        if (!started) { lastX = x; lastY = y; started = true; }
        dt = Math.Max(0.001, Math.Min(0.1, dt));
        double k = 1 - Math.Exp(-dt / Smooth);
        vx += ((x - lastX) / dt - vx) * k;
        vy += ((y - lastY) / dt - vy) * k;
        lastX = x; lastY = y;
        double ax = Math.Abs(vx), ay = Math.Abs(vy), speed = Math.Sqrt(vx * vx + vy * vy);
        if (ax > StartMoving && ax > 0.35 * ay) FacingLeft = vx < 0;

        if (attack >= 0)
        {
            attack += dt;
            if (pending > 0 && attack >= QuickEnd) { pending--; Swing(); }
            else if (attack >= AttackEnd) { attack = -1; State = ""; }
        }
        if (attack >= 0)
        {
            State = Swings % 2 == 1 ? "attack1" : "attack2";
            Frame = attack < Windup ? 0 : attack < StrikeEnd ? 1 : attack < 0.145 ? 2 : 3;
            return;
        }

        held += dt;
        string next = Pick(ax, ay, speed);
        if (next != State && (held >= Hold || State == "" || State == "idle"))
        {
            State = next; held = 0; phase = 0;
        }
        phase += dt * FrameRate(speed);
        Frame = (int)phase;
    }

    // Separate enter and leave limits stop it flickering between two states.
    string Pick(double ax, double ay, double speed)
    {
        bool moving = State != "idle" && State != "";
        if (speed < (moving ? StopMoving : StartMoving)) return "idle";
        vertical = vertical ? ay * 1.25 > ax : ay > ax * 1.25;
        bool fast = speed > RunSpeed * (State == "run" || State == "dive" ? 0.7 : 1);
        if (vertical) return vy < 0 ? "climb" : fast ? "dive" : "glide";
        return fast ? "run" : "walk";
    }

    double FrameRate(double speed)
    {
        switch (State)
        {
            case "walk": return Math.Min(18, 7 + 11 * speed / RunSpeed);
            case "run": return Math.Min(28, 16 + 4 * speed / RunSpeed);
            case "climb": return Math.Min(18, 6 + 8 * speed / RunSpeed);
            case "glide": return 11;
            case "dive": return 14;
            default: return 6.5;
        }
    }
}

/// <summary>The layered window that shows the sprite. Runs on its own thread, once per screen refresh.</summary>
class Overlay : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT Pos; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref Size size, IntPtr src, ref POINT srcPos, uint key, ref BLEND blend, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    static Thread thread;
    static volatile bool stop;
    static int activeSize;
    static volatile int runSpeed = 900;

    /// <summary>Starts, stops or resizes the sprite so it matches the settings.</summary>
    public static void Sync(bool on, int size, int speed)
    {
        runSpeed = speed;
        bool alive = thread != null && thread.IsAlive;
        if (on && alive && activeSize == size) return;
        if (alive) { stop = true; thread.Join(2000); }
        thread = null;
        if (!on) return;
        stop = false;
        activeSize = size;
        thread = new Thread(() => new Overlay(size).Run()) { IsBackground = true, Name = "Overlay" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    readonly int size;
    int cell;
    readonly Brain brain = new Brain();
    readonly Dictionary<string, IntPtr[]> right = new Dictionary<string, IntPtr[]>(), left = new Dictionary<string, IntPtr[]>();

    Overlay(int size) { this.size = size; }

    void Run()
    {
        try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), original = IntPtr.Zero;
        try
        {
            LoadFrames();
            // Layered, click-through, never focused, not in Alt+Tab, always on top.
            CreateHandle(new CreateParams { Caption = "HK-cursor sprite", Style = unchecked((int)0x80000000), ExStyle = 0x80000 | 0x20 | 0x8000000 | 0x80 | 0x8 });
            RawMouse(0x100, Handle); // receive clicks made in any window
            Loop(dc, ref original);
        }
        finally
        {
            RawMouse(0x1, IntPtr.Zero);
            if (Handle != IntPtr.Zero) DestroyHandle();
            if (original != IntPtr.Zero) SelectObject(dc, original);
            DeleteDC(dc);
            foreach (var set in new[] { right, left }) foreach (IntPtr[] row in set.Values) foreach (IntPtr b in row) DeleteObject(b);
        }
    }

    static void RawMouse(uint flags, IntPtr target)
    {
        var d = new[] { new RAWINPUTDEVICE { Page = 1, Usage = 2, Flags = flags, Target = target } };
        RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
    }

    void LoadFrames()
    {
        string dir = Engine.CursorDir;
        string[] rows = File.ReadAllLines(Path.Combine(dir, "dynamic.txt"));
        using (var sheet = new Bitmap(Path.Combine(dir, "dynamic_" + size + ".png")))
        {
            cell = sheet.Height / rows.Length;
            for (int r = 0; r < rows.Length; r++)
            {
                string[] p = rows[r].Split('|');
                int n = int.Parse(p[1]);
                right[p[0]] = new IntPtr[n];
                left[p[0]] = new IntPtr[n];
                for (int c = 0; c < n; c++)
                    using (Bitmap b = sheet.Clone(new Rectangle(c * cell, r * cell, cell, cell), PixelFormat.Format32bppArgb))
                    {
                        right[p[0]][c] = b.GetHbitmap(Color.FromArgb(0));
                        b.RotateFlip(RotateFlipType.RotateNoneFlipX);
                        left[p[0]][c] = b.GetHbitmap(Color.FromArgb(0));
                    }
            }
        }
    }

    void Loop(IntPtr dc, ref IntPtr original)
    {
        var clock = Stopwatch.StartNew();
        double last = 0, raised = -1;
        IntPtr shown = IntPtr.Zero;
        var at = new POINT { X = int.MinValue };
        bool visible = false;
        double scale = 0.8 * size / 74; // same scale as make_cursors.py
        int dx = (int)(size * 0.6) - cell / 2, dy = (int)(size - 88 * scale);
        while (!stop)
        {
            Application.DoEvents(); // delivers clicks to WndProc
            var info = new CURSORINFO { Size = Marshal.SizeOf(typeof(CURSORINFO)) };
            bool ok = GetCursorInfo(ref info);
            double now = clock.Elapsed.TotalSeconds;
            brain.RunSpeed = runSpeed;
            if (ok) brain.Step(info.Pos.X, info.Pos.Y, now - last);
            last = now;

            // Games and videos hide the pointer, so hide the sprite with it.
            bool want = ok && (info.Flags & 1) != 0;
            if (want)
            {
                IntPtr[] frames = (brain.FacingLeft ? left : right)[brain.State];
                IntPtr bmp = frames[brain.Frame % frames.Length];
                if (bmp != shown || info.Pos.X != at.X || info.Pos.Y != at.Y)
                {
                    IntPtr old = SelectObject(dc, bmp);
                    if (original == IntPtr.Zero) original = old;
                    var pos = new POINT { X = info.Pos.X + dx, Y = info.Pos.Y + dy };
                    var dim = new Size(cell, cell);
                    var zero = new POINT();
                    var blend = new BLEND { Alpha = 255, Format = 1 };
                    UpdateLayeredWindow(Handle, IntPtr.Zero, ref pos, ref dim, dc, ref zero, 0, ref blend, 2);
                    shown = bmp; at = info.Pos;
                }
                if (now - raised > 1) { SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); raised = now; }
            }
            if (want != visible) { ShowWindow(Handle, want ? 4 : 0); visible = want; }
            if (!want || DwmFlush() != 0) Thread.Sleep(8);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF) // WM_INPUT
        {
            uint n = 64, header = (uint)(8 + 2 * IntPtr.Size);
            var data = new byte[n];
            uint got = GetRawInputData(m.LParam, 0x10000003, data, ref n, header);
            if (got != uint.MaxValue && got >= header + 6 && BitConverter.ToInt32(data, 0) == 0)
            {
                ushort buttons = BitConverter.ToUInt16(data, (int)header + 4);
                if ((buttons & 0x1) != 0) brain.Click(); // left button down
                if ((buttons & 0x4) != 0) brain.Click(); // right button down
            }
        }
        base.WndProc(ref m);
    }
}
