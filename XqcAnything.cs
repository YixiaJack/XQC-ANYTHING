using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System;

[assembly: System.Reflection.AssemblyTitle("XQC ANYTHING")]
[assembly: System.Reflection.AssemblyProduct("XQC ANYTHING")]
[assembly: System.Reflection.AssemblyDescription("Windows 本地中英文语音输入")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

// Float above the active screen without taking keyboard focus.
internal sealed class SpeechBar : Form
{
    public Action FinishAction, CancelAction;
    public int Seconds, Level, Count;
    readonly Font timeFont = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
    public SpeechBar()
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(27, 34, 44);
        Cursor = Cursors.Hand;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(60, 24);
        using (GraphicsPath path = new GraphicsPath())
        {
            path.AddArc(0, 0, 24, 24, 90, 180);
            path.AddArc(36, 0, 24, 24, 270, 180);
            path.CloseFigure();
            Region = new Region(path);
        }
    }
    protected override bool ShowWithoutActivation
    {
        get {
            return true;
        }
    }
    protected override CreateParams CreateParams
    {
        get {
            CreateParams p = base.CreateParams;
            p.ExStyle |= 0x08000080;
            return p;
        }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021)
        {
            m.Result = (IntPtr)3;
            return;
        }
        base.WndProc(ref m);
    }
    public void Present(IntPtr target)
    {
        Rectangle area = Screen.FromHandle(target).WorkingArea;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 24);
        Level = Count = Seconds = 0;
        Show();
        Invalidate();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
            FinishAction();
        else if (e.Button == MouseButtons.Right)
            CancelAction();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush red = new SolidBrush(Color.FromArgb(255, 100, 96))) g.FillEllipse(red, 9, 9, 6, 6);
        TextRenderer.DrawText(g, string.Format("{0:00}:{1:00}", Seconds / 60, Seconds % 60), timeFont,
                              new Rectangle(18, 0, 34, 24), Color.White,
                              TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timeFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class XqcAnything : ApplicationContext
{
    const int Down = 0x020B, Up = 0x020C, MiddleDown = 0x0207, MiddleUp = 0x0208, WH_MOUSE_LL = 14;
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;

    static readonly string Startup =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "XQC ANYTHING.lnk");
    delegate IntPtr MouseCallback(int n, IntPtr msg, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, MouseCallback cb, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int n, IntPtr msg, IntPtr data);
    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] events, int size);
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public Payload data;
        public Input(ushort key, uint flags)
        {
            type = 1;
            data = new Payload();
            data.key.code = key;
            data.key.flags = flags;
        }
    }
    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)]
        public KeyData key;
        [FieldOffset(0)]
        public MouseData mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct KeyData
    {
        public ushort code, scan;
        public uint flags, time;
        public UIntPtr extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MouseData
    {
        public int x, y;
        public uint value, flags, time;
        public UIntPtr extra;
    }
    readonly SpeechBar bar = new SpeechBar();
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 80 };
    readonly Stopwatch elapsed = new Stopwatch();
    readonly Stopwatch finishing = new Stopwatch();
    readonly StringBuilder pending = new StringBuilder();
    Process worker;
    bool ready, listening, stopping, discard, submitOnDone, awaitEnter;
    readonly Stopwatch enterDelay = new Stopwatch();
    readonly Stopwatch lastPress = new Stopwatch();
    readonly Stopwatch lastEnter = new Stopwatch();
    static readonly Input[] ReturnKey = { new Input(13, 0), new Input(13, 2) };
    bool SendReturn(IntPtr target)
    {
        if (pause.Checked || Modifier() || !Eligible(target) || GetForegroundWindow() != target)
            return false;
        if (lastEnter.IsRunning && lastEnter.ElapsedMilliseconds < 350)
            return false;
        lastEnter.Restart();
        uint n = SendInput(2, ReturnKey, Marshal.SizeOf(typeof(Input)));
        if (n != 2)
        {
            Note("回车未送达，请检查终端权限。");
            return false;
        }
        return true;
    }
    // Send Return directly when idle. For dictation wait for DONE and recheck focus.
    void Submit(IntPtr target)
    {
        if (awaitEnter || discard || (lastPress.IsRunning && lastPress.ElapsedMilliseconds < 350))
            return;
        lastPress.Restart();
        if (listening || stopping)
        {
            if (target != destination || !Focused())
            {
                Stop(true);
                return;
            }
            submitOnDone = true;
            if (listening)
                Stop(false);
        }
        else
            SendReturn(target);
    }
    IntPtr destination, initialField;
    static readonly string Engine = Path.Combine(Dir, @"runtime\Scripts\python.exe");
    // Only type printable text. Return is a separate, explicit action.
    static Input[] Literal(string text)
    {
        List<Input> keys = new List<Input>();
        foreach (char c in text)
        {
            if (char.IsControl(c) || char.IsSurrogate(c) || c == 0x2028 || c == 0x2029)
                continue;
            Input a = new Input(0, 4);
            a.data.key.scan = c;
            keys.Add(a);
            a.data.key.flags = 6;
            keys.Add(a);
        }
        return keys.ToArray();
    }
    int written, high;
    void Status(string state)
    {
        try
        {
            File.WriteAllText(Path.Combine(Dir, "last-state.txt"),
                              DateTime.Now.ToString("s") + " " + state + " max=" + high +
                                  " decoded=" + bar.Count + " sent=" + written);
        }
        catch
        {
        }
    }
    void Note(string message)
    {
        tray.ShowBalloonTip(3500, "XQC ANYTHING", message, ToolTipIcon.Info);
    }
    void Boot()
    {
        if (worker != null)
            return;
        try
        {
            var p = new Process();
            p.StartInfo = new ProcessStartInfo(Engine, "-I -B -X utf8 stream.py") {
                WorkingDirectory = Dir,       UseShellExecute = false,       CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                string line = e.Data;
                try
                {
                    dispatcher.BeginInvoke((Action)delegate {
                        if (worker == p)
                            Receive(line);
                    });
                }
                catch (InvalidOperationException)
                {
                }
            };
            p.ErrorDataReceived += delegate {};
            p.Start();
            worker = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }
        catch
        {
            Shutdown();
            Note("无法加载本地识别模型。");
        }
    }
    void Shutdown()
    {
        Process p = worker;
        worker = null;
        ready = false;
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.StandardInput.Close();
                    if (!p.WaitForExit(200))
                        p.Kill();
                }
            }
            catch
            {
            }
            p.Dispose();
        }
        ResetSession();
    }
    void Command(string s)
    {
        try
        {
            worker.StandardInput.WriteLine(s);
            worker.StandardInput.Flush();
        }
        catch
        {
            Shutdown();
            Note("识别服务已断开，请重新按听写键。");
        }
    }
    bool Focused()
    {
        return destination != IntPtr.Zero && GetForegroundWindow() == destination && Eligible(destination) &&
               (initialField == IntPtr.Zero || Field(destination) == initialField);
    }
    void Begin(IntPtr target)
    {
        if (listening)
        {
            Stop(false);
            return;
        }
        if (stopping)
            return;
        if (!ready)
        {
            Boot();
            Note("正在加载本地模型，稍后请再按一次。");
            return;
        }
        high = written = bar.Count = 0;
        Status("pressed");
        destination = target;
        initialField = Field(target);
        listening = true;
        discard = false;
        pending.Clear();
        elapsed.Restart();
        poll.Start();
        Command("START " + shortcuts.Mode);
    }
    void Stop(bool cancel)
    {
        if (cancel)
        {
            discard = true;
            submitOnDone = false;
            pending.Clear();
        }
        if (!listening)
            return;
        bar.Hide();
        listening = false;
        stopping = true;
        finishing.Restart();
        Command(cancel ? "CANCEL" : "STOP");
    }
    void ResetSession()
    {
        bar.Hide();
        poll.Stop();
        submitOnDone = awaitEnter = false;
        enterDelay.Reset();
        listening = stopping = discard = false;
        initialField = destination = IntPtr.Zero;
        pending.Clear();
        elapsed.Reset();
        finishing.Reset();
    }
    void Receive(string line)
    {
        if (line == null)
        {
            Shutdown();
            Note("识别服务已退出。请运行 install.cmd 检查环境和词表。");
            return;
        }
        if (line == "READY")
        {
            ready = true;
            Status("ready");
            return;
        }
        if (!listening && !stopping)
            return;
        if (!Focused())
            Stop(true);
        if (line.StartsWith("LEVEL ") && listening)
        {
            int level;
            if (int.TryParse(line.Substring(6), out level))
            {
                bar.Level = level;
                high = Math.Max(high, level);
            }
            return;
        }
        if (line.StartsWith("DEVICE "))
            Status(line);
        if (line == "OPEN" && listening)
        {
            elapsed.Restart();
            bar.Present(destination);
            Status("recording");
        }
        if (line.StartsWith("ERROR "))
        {
            discard = true;
            submitOnDone = false;
            Note("录音未能完成，已取消发送。");
        }
        if (!discard && line.StartsWith("TEXT "))
        {
            string text = Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(5)));
            bar.Count += text.Length;
            pending.Append(text);
            Flush();
        }
        if (line == "DONE")
        {
            Flush();
            if (submitOnDone && !discard && Focused() && !Modifier() && !pause.Checked &&
                pending.Length == 0 && written == bar.Count)
            {
                submitOnDone = false;
                awaitEnter = true;
                enterDelay.Restart();
                return;
            }
            if (submitOnDone && !discard)
                Note("文字未完全写入，已取消发送。");
            Status(discard ? "focus-lost-or-cancelled" : "ended");
            if (!discard && bar.Count == 0 && elapsed.Elapsed.TotalSeconds > 2)
                Note(high < 18 ? "未收到清晰的声音。请检查麦克风是否静音、是否对准嘴边。"
                               : "未识别到语音。请对准麦克风正常说话。");
            ResetSession();
        }
    }
    void Flush()
    {
        if (pending.Length == 0 || discard || !Focused() || Modifier())
            return;
        Input[] strokes = Literal(pending.ToString());
        pending.Clear();
        if (strokes.Length == 0)
            return;
        if (!Focused() ||
            SendInput((uint)strokes.Length, strokes, Marshal.SizeOf(typeof(Input))) != strokes.Length)
        {
            Stop(true);
            Note("未能写入文字，请检查输入位置或应用权限。");
        }
        else
            written += strokes.Length / 2;
    }
    void Tick()
    {
        if (!Focused() || pause.Checked)
            Stop(true);
        if (awaitEnter)
        {
            if (discard || Modifier() || enterDelay.ElapsedMilliseconds > 900)
            {
                Status("submit-cancelled");
                ResetSession();
                return;
            }
            if (enterDelay.ElapsedMilliseconds >= 125)
            {
                bool ok = SendReturn(destination);
                Status(ok ? "submitted" : "submit-cancelled");
                ResetSession();
            }
            return;
        }
        if (listening)
        {
            int n = (int)elapsed.Elapsed.TotalSeconds;
            if (n >= 300)
                Stop(false);
            else if (!bar.Visible && n >= 6)
            {
                Shutdown();
                Note("麦克风启动超时。");
                return;
            }
            else if (bar.Seconds != n)
            {
                bar.Seconds = n;
                bar.Invalidate();
            }
        }
        if (stopping && finishing.Elapsed.TotalSeconds > 3)
        {
            Shutdown();
            return;
        }
        Flush();
    }
    readonly MouseCallback callback;
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly ToolStripMenuItem pause = new ToolStripMenuItem("暂停映射");
    readonly ToolStripMenuItem auto = new ToolStripMenuItem("登录时自动运行");
    readonly HotkeyControl dispatcher = new HotkeyControl();
    readonly System.Windows.Forms.Timer release = new System.Windows.Forms.Timer { Interval = 20 };
    readonly Stopwatch keyDelay = new Stopwatch();
    readonly ToolStripMenuItem listenHint = new ToolStripMenuItem { Enabled = false };
    readonly ToolStripMenuItem enterHint = new ToolStripMenuItem { Enabled = false };
    readonly ToolStripMenuItem language = new ToolStripMenuItem();
    readonly Icon icon = ShortcutDialog.TrayIcon();
    Shortcuts shortcuts = Shortcuts.Defaults;
    InputAction pendingAction;
    IntPtr keyWindow, keyField;
    bool armed, editing;
    IntPtr hook;
    int held = 0;
    static readonly int OwnId = Process.GetCurrentProcess().Id;
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        public int size, flags;
        public IntPtr active, focus, capture, menuOwner, moveSize, caret;
        public int l, t, r, b;
    }
    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr h, StringBuilder b, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetStyle(IntPtr h, int index);
    static string ClassOf(IntPtr h)
    {
        var name = new StringBuilder(128);
        GetClassName(h, name, name.Capacity);
        return name.ToString();
    }
    static IntPtr Field(IntPtr hwnd)
    {
        int pid;
        uint thread = GetWindowThreadProcessId(hwnd, out pid);
        GuiInfo info = new GuiInfo();
        info.size = Marshal.SizeOf(typeof(GuiInfo));
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info))
            return IntPtr.Zero;
        return info.focus;
    }
    static bool Eligible(IntPtr hwnd)
    {
        int pid;
        if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == OwnId)
            return false;
        string name = ClassOf(hwnd);
        if (name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd" ||
            name == "Shell_SecondaryTrayWnd")
            return false;
        IntPtr field = Field(hwnd);
        if (field != IntPtr.Zero && (GetStyle(field, -16) & 0x20) != 0)
        {
            string cls = ClassOf(field);
            if (cls.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
    static bool Modifier()
    {
        return GetAsyncKeyState(16) < 0 || GetAsyncKeyState(17) < 0 || GetAsyncKeyState(18) < 0 ||
               GetAsyncKeyState(91) < 0 || GetAsyncKeyState(92) < 0;
    }
    static InputAction Map(Shortcuts settings, Keys button, bool paused, bool injected, bool modified, bool eligible)
    {
        if (!Shortcuts.Mouse(button) || paused || injected || modified || !eligible)
            return InputAction.None;
        return settings.For(button);
    }

    void Trigger(InputAction action, IntPtr target)
    {
        if (!armed || editing || pause.Checked || Modifier() || GetForegroundWindow() != target || !Eligible(target))
            return;
        if (action == InputAction.Submit)
            Submit(target);
        else if (action == InputAction.Dictate)
            Begin(target);
    }

    // Wait for the user's Ctrl/Alt/Shift to be released before injecting text
    // or Return. Drop the request on focus changes or an extended hold.
    void KeyboardPressed(InputAction action)
    {
        if (!armed || editing || pause.Checked || release.Enabled)
            return;
        IntPtr target = GetForegroundWindow();
        if (!Eligible(target))
            return;
        if (!Modifier())
        {
            Trigger(action, target);
            return;
        }
        pendingAction = action;
        keyWindow = target;
        keyField = Field(target);
        keyDelay.Restart();
        release.Start();
    }

    void CheckRelease()
    {
        if (!armed || editing || pause.Checked || keyDelay.ElapsedMilliseconds > 1500 ||
            GetForegroundWindow() != keyWindow || (keyField != IntPtr.Zero && Field(keyWindow) != keyField))
        {
            release.Stop();
            return;
        }
        if (!Modifier())
        {
            release.Stop();
            Trigger(pendingAction, keyWindow);
        }
    }

    static Keys MouseButton(int message, int data)
    {
        if (message == MiddleDown || message == MiddleUp)
            return Keys.MButton;
        if (message != Down && message != Up)
            return Keys.None;
        int id = (int)((uint)data >> 16);
        return id == 1 ? Keys.XButton1 : id == 2 ? Keys.XButton2 : Keys.None;
    }

    // Consume both edges of mapped clicks. Leave modified and injected input alone.
    IntPtr HandleMouse(int n, IntPtr msg, IntPtr data)
    {
        int m = (int)msg;
        if (n >= 0 && armed && !editing && (m == Down || m == Up || m == MiddleDown || m == MiddleUp))
        {
            Keys button = MouseButton(m, Marshal.ReadInt32(data, 8));
            int bit = 1 << (int)button;
            bool injected = (Marshal.ReadInt32(data, 12) & 1) != 0;
            if (!injected && (m == Up || m == MiddleUp) && (held & bit) != 0)
            {
                held &= ~bit;
                return new IntPtr(1);
            }
            if (!injected && (m == Down || m == MiddleDown) && shortcuts.For(button) != InputAction.None)
            {
                if ((held & bit) != 0)
                    return new IntPtr(1);
                IntPtr target = GetForegroundWindow();
                InputAction action = Map(shortcuts, button, pause.Checked, injected, Modifier(), Eligible(target));
                if (action != InputAction.None)
                {
                    held |= bit;
                    dispatcher.BeginInvoke((Action)delegate { Trigger(action, target); });
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(hook, n, msg, data);
    }

    void Disarm()
    {
        armed = false;
        release.Stop();
        dispatcher.ReleaseKeys();
        if (hook != IntPtr.Zero)
            UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        held = 0;
    }

    string Arm(Shortcuts value)
    {
        Disarm();
        string error = dispatcher.Bind(value);
        if (error != null)
            return error;
        if (Shortcuts.Mouse(value.Dictate) || Shortcuts.Mouse(value.Submit))
        {
            hook = SetWindowsHookEx(WH_MOUSE_LL, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
            {
                dispatcher.ReleaseKeys();
                return "无法启用鼠标按键。请改用键盘快捷键，或重启程序。";
            }
        }
        armed = true;
        return null;
    }

    string Apply(Shortcuts value)
    {
        string error = Arm(value);
        if (error != null)
            return error;
        try
        {
            value.Save(Shortcuts.SettingsFile);
        }
        catch (Exception)
        {
            Disarm();
            return "无法保存按键设置，请检查本地应用数据目录的写入权限。";
        }
        shortcuts = value;
        if (pause.Checked)
            Disarm();
        return null;
    }

    void RestoreBindings()
    {
        if (!pause.Checked)
        {
            string error = Arm(shortcuts);
            if (error != null)
            {
                pause.Checked = true;
                Note(error + " 已暂停映射。");
            }
        }
        UpdateMenu();
    }

    static bool NeedsSetup()
    {
        if (!File.Exists(Engine) || !File.Exists(Path.Combine(Dir, "bilingual.py")))
            return true;
        foreach (string file in new[] { "tokens.txt", "bpe.vocab", "encoder-epoch-99-avg-1.int8.onnx",
                                        "decoder-epoch-99-avg-1.onnx", "joiner-epoch-99-avg-1.int8.onnx",
                                        @"english\tokens.txt", @"english\encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx",
                                        @"english\decoder-epoch-99-avg-1-chunk-16-left-128.onnx",
                                        @"english\joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx" })
            if (!File.Exists(Path.Combine(Dir, "model", file)))
                return true;
        return false;
    }

    bool Configure(bool first, string error)
    {
        if (editing)
            return false;
        editing = true;
        if (listening || stopping)
            Stop(true);
        Disarm();
        tray.Visible = false;
        bool ok;
        using (var dialog = new ShortcutDialog(shortcuts, first, NeedsSetup(), error, Apply))
            ok = dialog.ShowDialog() == DialogResult.OK;
        editing = false;
        if (!first)
        {
            tray.Visible = true;
            if (!ok)
                RestoreBindings();
            else if (!pause.Checked)
                Boot();
        }
        UpdateMenu();
        return ok;
    }

    void Start()
    {
        string error;
        shortcuts = Shortcuts.Load(Shortcuts.SettingsFile, out error);
        bool configure = shortcuts.ShowOnStart || NeedsSetup() || error != null;
        if (!configure)
            error = Arm(shortcuts);
        if (configure || error != null)
        {
            if (!Configure(true, error))
            {
                ExitThread();
                return;
            }
        }
        UpdateMenu();
        tray.Visible = true;
        Boot();
        Note(Shortcuts.Name(shortcuts.Dictate) + " 开始或停止听写。双击托盘图标可更改按键。");
    }

    void UpdateMenu()
    {
        auto.Checked = File.Exists(Startup);
        language.Text = "听写语言 · " + Shortcuts.ModeName(shortcuts.Mode);
        foreach (ToolStripMenuItem choice in language.DropDownItems)
            choice.Checked = (string)choice.Tag == shortcuts.Mode;
        listenHint.Text = Shortcuts.Name(shortcuts.Dictate) + "    开始或停止听写";
        enterHint.Text = Shortcuts.Name(shortcuts.Submit) + "    回车发送";
        enterHint.Visible = shortcuts.Submit != Keys.None;
        tray.Text = "XQC ANYTHING · " + (pause.Checked ? "已暂停" : Shortcuts.ModeName(shortcuts.Mode) +
                    " · " + Shortcuts.Name(shortcuts.Dictate));
    }

    void ChangeLanguage(string mode)
    {
        var changed = new Shortcuts(shortcuts.Dictate, shortcuts.Submit, shortcuts.ShowOnStart, mode);
        try
        {
            changed.Save(Shortcuts.SettingsFile);
            shortcuts = changed;
            UpdateMenu();
        }
        catch (Exception)
        {
            Note("未能保存听写语言，请检查设置目录权限。");
        }
    }

    void SwitchStartup()
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Startup);
            if (File.Exists(Startup))
            {
                if (!String.Equals((string)link.TargetPath, Application.ExecutablePath,
                                   StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("同名启动项指向其他程序，请先检查启动文件夹。");
                File.Delete(Startup);
            }
            else
            {
                link.TargetPath = Application.ExecutablePath;
                link.WorkingDirectory = Dir;
                link.Description = "XQC ANYTHING";
                link.Save();
            }
        }
        catch (Exception e)
        {
            tray.ShowBalloonTip(3000, "无法更改登录启动", e.Message, ToolTipIcon.Warning);
        }
        UpdateMenu();
    }
    XqcAnything()
    {
        dispatcher.CreateControl();
        bar.FinishAction = delegate
        {
            Stop(false);
        };
        bar.CancelAction = delegate
        {
            Stop(true);
        };
        poll.Tick += delegate
        {
            Tick();
        };
        callback = HandleMouse;
        dispatcher.Pressed = KeyboardPressed;
        release.Tick += delegate { CheckRelease(); };
        pause.CheckOnClick = true;
        pause.Click += delegate {
            if (pause.Checked)
            {
                Disarm();
                if (listening || stopping)
                    Stop(true);
            }
            RestoreBindings();
        };
        auto.Click += delegate { SwitchStartup(); };
        menu.Items.Add("听写设置…", null, delegate { Configure(false, null); });
        foreach (string option in new[] { "auto", "en", "fast" })
        {
            string mode = option;
            var item = new ToolStripMenuItem(Shortcuts.ModeName(mode)) { Tag = mode };
            item.Click += delegate { ChangeLanguage(mode); };
            language.DropDownItems.Add(item);
        }
        menu.Items.Add(language);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(listenHint);
        menu.Items.Add(enterHint);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(pause);
        menu.Items.Add(auto);
        menu.Items.Add("退出", null, delegate { ExitThread(); });
        tray.ContextMenuStrip = menu;
        tray.Icon = icon;
        tray.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left)
                Configure(false, null);
        };
        dispatcher.BeginInvoke((Action)Start);
    }

    protected override void ExitThreadCore()
    {
        Disarm();
        release.Dispose();
        Shutdown();
        poll.Dispose();
        bar.Dispose();
        dispatcher.Enabled = false;
        tray.Visible = false;
        tray.Dispose();
        icon.Dispose();
        menu.Dispose();
        dispatcher.Dispose();
        base.ExitThreadCore();
    }
    static int SelfTest()
    {
        if (Marshal.SizeOf(typeof(Input)) != (IntPtr.Size == 8 ? 40 : 28))
            return 2;
        Input[] sample = Literal("你A好\r\n\t\u001b");
        if (sample.Length != 6)
            return 3;
        for (int i = 0; i < 6; i++)
            if (sample[i].type != 1 || sample[i].data.key.code != 0 ||
                sample[i].data.key.scan != "你A好"[i / 2] ||
                sample[i].data.key.flags != (i % 2 == 0 ? 4 : 6))
                return 4;
        if (!File.Exists(Engine))
            return 7;
        using (SpeechBar test = new SpeechBar())
        {
            if (test.Visible)
                return 8;
            test.CreateControl();
            using (Bitmap bmp = new Bitmap(test.Width, test.Height))
            {
                test.DrawToBitmap(bmp, test.ClientRectangle);
            }
        }
        foreach (Keys button in new[] { Keys.None, Keys.XButton1, Keys.XButton2, Keys.MButton, Keys.LButton })
            for (int mask = 0; mask < 16; mask++)
            {
                InputAction expected = mask == 8 ? Shortcuts.Defaults.For(button) : InputAction.None;
                if (Map(Shortcuts.Defaults, button, (mask & 1) != 0, (mask & 2) != 0,
                        (mask & 4) != 0, (mask & 8) != 0) != expected)
                    return 5;
            }
        var alternate = new Shortcuts(Keys.MButton, Keys.XButton1, false);
        if (Map(alternate, MouseButton(MiddleDown, 0), false, false, false, true) != InputAction.Dictate ||
            Map(alternate, MouseButton(Down, 1 << 16), false, false, false, true) != InputAction.Submit ||
            Map(alternate, MouseButton(Down, 2 << 16), false, false, false, true) != InputAction.None ||
            MouseButton(0x0201, 0) != Keys.None ||
            new Shortcuts(Keys.F8, Keys.F8, false).Error == null ||
            new Shortcuts(Keys.Control | Keys.Shift | Keys.D, Keys.None, true).Error != null ||
            new Shortcuts(Keys.A, Keys.F9, false).Error == null)
            return 9;
        using (var dialog = new ShortcutDialog(alternate, true, false, null, delegate { return null; }))
        using (var image = new Bitmap(dialog.Width, dialog.Height))
            dialog.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
        if (Eligible(IntPtr.Zero))
            return 6;
        return 0;
    }
    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length == 1 && args[0] == "--test")
            return SelfTest();
        bool owner;
        // Share the original mutex so two editions cannot both map the buttons.
        using (var single = new Mutex(true, @"Local\TerminalVoiceButton-81D78532", out owner))
        {
            if (!owner)
            {
                MessageBox.Show("已有语音侧键程序正在运行。请先从托盘退出原程序。", "XQC ANYTHING");
                return 0;
            }
            using (var context = new XqcAnything()) Application.Run(context);
        }
        return 0;
    }
}
