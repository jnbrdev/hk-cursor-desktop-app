// HK-cursor: swaps the live Windows cursors for animated ones.
// It never edits the Windows cursor scheme; restoring just reloads that scheme.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("HK-cursor")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Native
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadImage(IntPtr inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint action, uint param, IntPtr data, uint winIni);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint key);
    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}

class Anim
{
    public string Id, Label;
    public int Frames, Delay;
    public Bitmap Strip;

    public void Draw(Graphics g, Rectangle r, long ms)
    {
        int f = (int)(ms / Delay % Frames), s = Strip.Height;
        g.DrawImage(Strip, r, new Rectangle(f * s, 0, s, s), GraphicsUnit.Pixel);
    }
}

class Role
{
    public string Key, Label;
    public uint[] CursorIds;
    public bool Tip; // draw the small pointer so the click point is clear
    public Role(string key, string label, bool tip, params uint[] ids) { Key = key; Label = label; Tip = tip; CursorIds = ids; }
}

class Preset
{
    public string Label;
    public string[] Anims; // same order as Engine.Roles
    public Preset(string label, params string[] anims) { Label = label; Anims = anims; }
}

static class Engine
{
    public const string None = "default";
    static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string DataDir = Path.Combine(AppData, "HK-cursor");
    static readonly string SettingsFile = Path.Combine(DataDir, "settings.txt");
    public static string CursorDir;

    public static readonly Role[] Roles = {
        new Role("normal", "Normal", true, 32512),
        new Role("link", "Link", true, 32649),
        new Role("working", "Working", true, 32650),
        new Role("busy", "Busy", false, 32514),
        new Role("move", "Move", false, 32646),
        new Role("blocked", "Blocked", true, 32648),
    };
    public static readonly Preset[] Presets = {
        new Preset("Wanderer", "idle", "slash", "walk", "crawl", "glide", "tumble"),
        new Preset("Explorer", "walk", "jump", "stroll", "climb", "glide", "duck"),
        new Preset("Shadow", "shadow", "shadowleap", "shadow", "shadowleap", "shadowleap", "greymask"),
        new Preset("Trinkets", "mask", "moon", "bag", "moon", "mask", "greymask"),
    };

    public static readonly List<Anim> Anims = new List<Anim>();
    public static readonly Dictionary<string, string> Choice = new Dictionary<string, string>();
    public static int Size = 64;
    public static bool On = true, Dynamic = true;
    public static int RunSpeed = 900; // pixels per second at which Dynamic starts running

    public static Anim Find(string id) { return Anims.FirstOrDefault(a => a.Id == id); }

    /// <summary>Unpacks the cursors held inside the exe. Windows can only load cursors from files.</summary>
    static void Unpack()
    {
        using (Stream packed = Assembly.GetExecutingAssembly().GetManifestResourceStream("cursors.zip"))
        {
            string hash;
            using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(packed), 0, 6).Replace("-", "");
            CursorDir = Path.Combine(DataDir, "cursors-" + hash); // a new build gets a new folder
            if (Directory.Exists(CursorDir)) return;

            // Unpack under another name first, so an interrupted run never leaves a half-filled folder.
            string temp = CursorDir + ".tmp";
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            Directory.CreateDirectory(temp);
            packed.Position = 0;
            using (var zip = new ZipArchive(packed, ZipArchiveMode.Read))
                foreach (ZipArchiveEntry entry in zip.Entries)
                    using (Stream from = entry.Open())
                    using (FileStream to = File.Create(Path.Combine(temp, entry.Name))) from.CopyTo(to);
            Directory.Move(temp, CursorDir);
        }
        foreach (string old in Directory.GetDirectories(DataDir, "cursors-*"))
            if (old != CursorDir) try { Directory.Delete(old, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static void Load()
    {
        Unpack();
        foreach (string line in File.ReadAllLines(Path.Combine(CursorDir, "animations.txt")))
        {
            string[] p = line.Split('|');
            if (p.Length != 4) continue;
            Anims.Add(new Anim {
                Id = p[0], Label = p[1], Frames = int.Parse(p[2]), Delay = int.Parse(p[3]),
                Strip = new Bitmap(Path.Combine(CursorDir, p[0] + ".png"))
            });
        }
        Use(Presets[0]);
        // Earlier versions kept settings beside the exe.
        string file = File.Exists(SettingsFile) ? SettingsFile : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");
        if (!File.Exists(file)) return;
        foreach (string line in File.ReadAllLines(file))
        {
            string[] p = line.Split(new[] { '=' }, 2);
            if (p.Length != 2) continue;
            int n;
            if (p[0] == "size") { if (int.TryParse(p[1], out n) && (n == 48 || n == 64 || n == 96)) Size = n; }
            else if (p[0] == "on") On = p[1] == "1";
            else if (p[0] == "dynamic") Dynamic = p[1] == "1";
            else if (p[0] == "run") { if (int.TryParse(p[1], out n) && n > 0) RunSpeed = n; }
            else if (Choice.ContainsKey(p[0]) && (p[1] == None || Find(p[1]) != null)) Choice[p[0]] = p[1];
        }
    }

    public static void Save()
    {
        var lines = new List<string> { "on=" + (On ? "1" : "0"), "size=" + Size, "dynamic=" + (Dynamic ? "1" : "0"), "run=" + RunSpeed };
        lines.AddRange(Choice.Select(c => c.Key + "=" + c.Value));
        try { File.WriteAllLines(SettingsFile, lines); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static void Use(Preset p)
    {
        for (int i = 0; i < Roles.Length; i++) Choice[Roles[i].Key] = p.Anims[i];
    }

    public static Preset Current()
    {
        return Presets.FirstOrDefault(p => !Roles.Where((r, i) => Choice[r.Key] != p.Anims[i]).Any());
    }

    public static void Restore() { Native.SystemParametersInfo(0x57, 0, IntPtr.Zero, 0); } // SPI_SETCURSORS

    /// <summary>Applies the current choices; returns an error message or null.</summary>
    public static string Apply()
    {
        Restore();
        Overlay.Sync(On && Dynamic, Size, RunSpeed);
        if (!On) return null;
        if (Dynamic) return SetCursor("pointer_" + Size + ".ani", 32512); // small pointer; the sprite follows it
        string error = null;
        foreach (Role r in Roles)
        {
            string id = Choice[r.Key];
            if (id == None) continue;
            foreach (uint cursor in r.CursorIds)
                error = SetCursor(id + (r.Tip ? "_tip_" : "_plain_") + Size + ".ani", cursor) ?? error;
        }
        return error;
    }

    static string SetCursor(string file, uint cursor)
    {
        IntPtr h = Native.LoadImage(IntPtr.Zero, Path.Combine(CursorDir, file), 2, Size, Size, 0x10);
        return h != IntPtr.Zero && Native.SetSystemCursor(h, cursor) ? null : "Could not load " + file;
    }
}

static class Theme
{
    public static readonly Color Back = Color.FromArgb(24, 27, 38), Side = Color.FromArgb(31, 35, 49),
        Tile = Color.FromArgb(62, 70, 94), Hover = Color.FromArgb(76, 86, 114), Accent = Color.FromArgb(158, 190, 255),
        Text = Color.FromArgb(236, 239, 248), Muted = Color.FromArgb(166, 174, 196);

    public static GraphicsPath Round(Rectangle r, int d)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>A keyboard-accessible tile, optionally with an animated sprite.</summary>
class Tile : Button
{
    public Func<Anim> Sprite = () => null;
    public Func<bool> Selected = () => false;
    public string Caption = "", Empty = "";
    public int Art = 72;
    bool hover;

    public Tile()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        MouseEnter += delegate { hover = true; Invalidate(); };
        MouseLeave += delegate { hover = false; Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var r = new Rectangle(1, 1, Width - 3, Height - 3);
        using (GraphicsPath p = Theme.Round(r, 14))
        using (var fill = new SolidBrush(hover ? Theme.Hover : Theme.Tile))
        {
            g.FillPath(fill, p);
            if (Selected()) using (var pen = new Pen(Theme.Accent, 2.4f)) g.DrawPath(pen, p);
            else if (Focused && ShowFocusCues) using (var pen = new Pen(Theme.Muted, 1f)) g.DrawPath(pen, p);
        }
        const TextFormatFlags mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        if (Art == 0) { TextRenderer.DrawText(g, Caption, Font, r, Theme.Text, mid); return; }
        var box = new Rectangle((Width - Art) / 2, 8, Art, Art);
        Anim a = Sprite();
        if (a != null) a.Draw(g, box, Environment.TickCount & int.MaxValue);
        else TextRenderer.DrawText(g, Empty, Font, box, Theme.Muted, mid | TextFormatFlags.WordBreak);
        TextRenderer.DrawText(g, Caption, Font, new Rectangle(2, Height - 27, Width - 4, 22), Theme.Text, mid);
    }
}

class MainForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "HK-cursor";
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer frames = new System.Windows.Forms.Timer { Interval = 50 };
    readonly System.Windows.Forms.Timer reapply = new System.Windows.Forms.Timer { Interval = 800 };
    readonly List<Tile> tiles = new List<Tile>();
    readonly Label galleryTitle = new Label(), status = new Label();
    Tile power;
    Role role = Engine.Roles[0];
    bool quitting, hotkey, startHidden;

    public MainForm(bool hidden)
    {
        startHidden = hidden;
        Text = "HK-cursor";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(960, 680);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back; ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 10f, GraphicsUnit.Point);
        BuildSide();
        BuildMain();
        BuildTray();

        frames.Tick += delegate { if (Visible && WindowState != FormWindowState.Minimized) foreach (Tile t in tiles) if (t.Art > 0) t.Invalidate(); };
        frames.Start();
        // Windows reloads its own cursors after theme, display, sleep and lock changes.
        reapply.Tick += delegate { reapply.Stop(); Engine.Apply(); };
        SystemEvents.UserPreferenceChanged += delegate { Later(); };
        SystemEvents.DisplaySettingsChanged += delegate { Later(); };
        SystemEvents.PowerModeChanged += delegate(object s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Later(); };
        SystemEvents.SessionSwitch += delegate(object s, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) Later(); };

        IntPtr handle = Handle; // create it now so the hotkey works while hidden
        hotkey = Native.RegisterHotKey(handle, 1, 0x4003, (uint)Keys.K); // Ctrl+Alt+K, no repeat
        Changed();
    }

    void Later()
    {
        if (IsDisposed || quitting) return;
        BeginInvoke((Action)delegate { reapply.Stop(); reapply.Start(); });
    }

    Label Heading(Control parent, string text, int x, int y)
    {
        var l = new Label { Text = text, Location = new Point(x, y), AutoSize = true, Font = new Font("Segoe UI Semibold", 11f) };
        parent.Controls.Add(l);
        return l;
    }

    Tile Add(Control parent, string caption, Rectangle r, int art, Action click)
    {
        var t = new Tile { Caption = caption, AccessibleName = caption, Bounds = r, Art = art };
        t.Click += delegate { click(); };
        tiles.Add(t);
        parent.Controls.Add(t);
        return t;
    }

    void BuildSide()
    {
        var side = new Panel { Bounds = new Rectangle(0, 0, 220, 680), BackColor = Theme.Side };
        Controls.Add(side);
        Heading(side, "Sets", 18, 18);
        int y = 48;
        Tile dyn = Add(side, "Dynamic", new Rectangle(18, y, 184, 74), 40, UseDynamic);
        dyn.Sprite = () => Engine.Find(new[] { "walk", "climb", "glide", "slash" }[(Environment.TickCount & int.MaxValue) / 1200 % 4]);
        dyn.Selected = () => Engine.On && Engine.Dynamic;
        y += 80;
        foreach (Preset p in Engine.Presets)
        {
            Preset preset = p;
            Tile t = Add(side, p.Label, new Rectangle(18, y, 184, 74), 40, delegate { UsePreset(preset); });
            t.Sprite = () => Engine.Find(preset.Anims[0]);
            t.Selected = () => Engine.On && !Engine.Dynamic && Engine.Current() == preset;
            y += 80;
        }
        Heading(side, "Size", 18, y + 8);
        int x = 18;
        foreach (int s in new[] { 48, 64, 96 })
        {
            int size = s;
            Tile t = Add(side, s == 48 ? "Small" : s == 64 ? "Medium" : "Large", new Rectangle(x, y + 36, 58, 34), 0,
                delegate { Engine.Size = size; Changed(); });
            t.Font = new Font("Segoe UI", 8.5f);
            t.Selected = () => Engine.Size == size;
            x += 63;
        }
        power = Add(side, "", new Rectangle(18, y + 88, 184, 42), 0, Toggle);
        var auto = new CheckBox { Text = "Start with Windows", Location = new Point(20, y + 140), AutoSize = true, Checked = StartsWithWindows() };
        auto.CheckedChanged += delegate { SetStartup(auto.Checked); };
        side.Controls.Add(auto);
        side.Controls.Add(new Label { Text = "Created by Lagtn", Location = new Point(18, y + 172), AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9f) });
    }

    void BuildMain()
    {
        Heading(this, "Choose which cursor to change", 244, 18);
        int x = 244;
        foreach (Role r in Engine.Roles)
        {
            Role mine = r;
            Tile t = Add(this, r.Label, new Rectangle(x, 48, 108, 100), 60, delegate { role = mine; RefreshUi(); });
            t.Sprite = () => Engine.Find(Engine.Choice[mine.Key]);
            t.Empty = "Windows";
            t.Selected = () => !Engine.Dynamic && role == mine;
            x += 116;
        }
        galleryTitle.Location = new Point(244, 168);
        galleryTitle.AutoSize = true;
        galleryTitle.Font = new Font("Segoe UI Semibold", 11f);
        Controls.Add(galleryTitle);
        for (int i = 0; i <= Engine.Anims.Count; i++)
        {
            Anim a = i == 0 ? null : Engine.Anims[i - 1];
            string id = a == null ? Engine.None : a.Id;
            var r = new Rectangle(244 + i % 6 * 116, 198 + i / 6 * 122, 108, 114);
            Tile t = Add(this, a == null ? "Windows default" : a.Label, r, 74, delegate {
                Engine.Choice[role.Key] = id; Engine.On = true; Engine.Dynamic = false; Changed();
            });
            if (a == null) { t.Font = new Font("Segoe UI", 8.5f); t.Empty = "None"; }
            t.Sprite = () => a;
            t.Selected = () => !Engine.Dynamic && Engine.Choice[role.Key] == id;
        }
        Heading(this, "Dynamic: start running at", 244, 584);
        int bx = 460;
        foreach (int s in new[] { 500, 900, 1600 })
        {
            int speed = s;
            Tile t = Add(this, s == 500 ? "Low speed" : s == 900 ? "Medium speed" : "High speed", new Rectangle(bx, 578, 124, 34), 0,
                delegate { Engine.RunSpeed = speed; UseDynamic(); });
            t.Font = new Font("Segoe UI", 9f);
            t.Selected = () => Engine.RunSpeed == speed;
            bx += 132;
        }
        status.Bounds = new Rectangle(244, 640, 696, 24);
        status.ForeColor = Theme.Muted;
        Controls.Add(status);
    }

    void BuildTray()
    {
        tray.Icon = Icon;
        tray.Text = "HK-cursor";
        tray.Visible = true;
        tray.DoubleClick += delegate { Open(); };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, delegate { Open(); });
        menu.Items.Add("-");
        var dynamic = new ToolStripMenuItem("Dynamic", null, delegate { UseDynamic(); });
        menu.Opening += delegate { dynamic.Checked = Engine.On && Engine.Dynamic; };
        menu.Items.Add(dynamic);
        foreach (Preset p in Engine.Presets)
        {
            Preset preset = p;
            var item = new ToolStripMenuItem(p.Label, null, delegate { UsePreset(preset); });
            menu.Opening += delegate { item.Checked = Engine.On && !Engine.Dynamic && Engine.Current() == preset; };
            menu.Items.Add(item);
        }
        menu.Items.Add("-");
        var toggle = new ToolStripMenuItem("", null, delegate { Toggle(); });
        menu.Opening += delegate { toggle.Text = PowerText(); };
        menu.Items.Add(toggle);
        menu.Items.Add("Quit", null, delegate { quitting = true; Close(); });
        tray.ContextMenuStrip = menu;
    }

    static string PowerText() { return Engine.On ? "Restore Windows cursors" : "Turn custom cursors on"; }
    void UsePreset(Preset p) { Engine.Use(p); Engine.On = true; Engine.Dynamic = false; Changed(); }
    void UseDynamic() { Engine.On = Engine.Dynamic = true; Changed(); }
    void Toggle() { Engine.On = !Engine.On; Changed(); }

    void NextPreset()
    {
        // Dynamic, then each set, then round again.
        int i = !Engine.On ? -2 : Engine.Dynamic ? -1 : Array.IndexOf(Engine.Presets, Engine.Current());
        if (i == -2 || i == Engine.Presets.Length - 1) UseDynamic();
        else UsePreset(Engine.Presets[i + 1]);
    }

    void Changed()
    {
        string error = Engine.Apply();
        Engine.Save();
        RefreshUi();
        status.Text = error ?? (hotkey ? "Ctrl+Alt+K switches to the next set from anywhere. " : "")
            + "Closing this window keeps the cursors on.";
    }

    void RefreshUi()
    {
        galleryTitle.Text = "Animation for: " + role.Label;
        power.Caption = power.AccessibleName = PowerText();
        foreach (Tile t in tiles) t.Invalidate();
    }

    public void Open()
    {
        startHidden = false;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    static bool StartsWithWindows()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null;
    }

    static void SetStartup(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray");
            else k.DeleteValue(RunName, false);
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(value && !startHidden); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312) NextPreset(); // WM_HOTKEY
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        quitting = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Native.UnregisterHotKey(Handle, 1);
        tray.Visible = false;
        base.OnFormClosed(e);
        Application.Exit();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool first;
        using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, "HK-cursor.Show", out first))
        {
            if (!first) { show.Set(); return; } // already running: bring that window up
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { Engine.Load(); }
            catch (Exception e)
            {
                MessageBox.Show("The cursors could not be unpacked.\n\n" + e.Message, "HK-cursor");
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += delegate { Engine.Restore(); };
            try
            {
                var form = new MainForm(args.Contains("--tray"));
                ThreadPool.RegisterWaitForSingleObject(show, delegate {
                    if (!form.IsDisposed) form.BeginInvoke((Action)form.Open);
                }, null, -1, false);
                // For checking the layout: --screenshot <file.png> renders the window and quits.
                int shot = Array.IndexOf(args, "--screenshot");
                if (shot >= 0 && shot + 1 < args.Length)
                    form.Shown += delegate {
                        using (var b = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size));
                            b.Save(args[shot + 1]);
                        }
                        Application.Exit();
                    };
                if (args.Contains("--tray")) Application.Run();
                else Application.Run(form);
            }
            finally { Overlay.Sync(false, 0, 1); Engine.Restore(); }
        }
    }
}
