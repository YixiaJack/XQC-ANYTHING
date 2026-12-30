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
[assembly: System.Reflection.AssemblyDescription("Windows 侧键听写 · 微信联网直输和本地识别")]
[assembly: System.Reflection.AssemblyVersion("1.3.0.0")]

// Float above the active screen without taking keyboard focus.
internal sealed class SpeechBar : Form
{
    public Action FinishAction, CancelAction;
    public int Seconds, Level, Count;
    public bool Waiting, Finished;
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
        using (SolidBrush dot = new SolidBrush(Waiting ? Color.FromArgb(255, 192, 67) : Color.FromArgb(255, 100, 96)))
            g.FillEllipse(dot, 9, 9, 6, 6);
        string caption = Finished ? "待写入" : string.Format("{0:00}:{1:00}", Seconds / 60, Seconds % 60);
        TextRenderer.DrawText(g, caption, timeFont,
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
    static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInput info);
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint size, tick; }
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
    bool online;
    bool ready, listening, stopping, discard, submitOnDone, awaitEnter;
    bool recognitionDone, pinnedByUs;
    readonly FocusHold hold = new FocusHold();
    readonly Stopwatch waitForField = new Stopwatch();
    uint destinationThread, lastInput;
    int destinationProcess;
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
            if (target != destination || !Focused() || hold.Away)
            {
                submitOnDone = false;
                Stop(false);
                Note("已结束听写。返回原输入框后只补文字，不回车。");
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
                              DateTime.Now.ToString("s") + " " + (online ? "wechat-" : "") + state + " max=" + high +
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
        if (worker != null && online != shortcuts.UseWeType)
            Shutdown();
        if (worker != null)
            return;
        online = shortcuts.UseWeType;
        try
        {
            var p = new Process();
            string script = online ? "wetype_stream.py" : "stream.py";
            p.StartInfo = new ProcessStartInfo(online ? Shortcuts.CloudPython : Engine, "-I -B -X utf8 " + script) {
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
            Note(online ? "微信识别组件未能启动。可从听写模式切换到中英自动。" : "无法加载本地识别模型。");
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
    static uint InputStamp()
    {
        var info = new LastInput { size = 8 };
        return GetLastInputInfo(ref info) ? info.tick : 0;
    }

    bool DestinationAlive()
    {
        int pid;
        return destination != IntPtr.Zero && destinationThread != 0 &&
            GetWindowThreadProcessId(destination, out pid) == destinationThread && pid == destinationProcess;
    }

    static bool SetPinned(IntPtr window, bool on)
    {
        // Preserve position, size, owner order and activation.
        return SetWindowPos(window, new IntPtr(on ? -1 : -2), 0, 0, 0, 0, 0x0213);
    }

    void Unpin()
    {
        if (pinnedByUs && DestinationAlive())
            SetPinned(destination, false);
        pinnedByUs = false;
    }

    bool Focused()
    {
        return DestinationAlive() && GetForegroundWindow() == destination && IsWindowEnabled(destination) &&
               IsWindowVisible(destination) && !IsIconic(destination) && Eligible(destination) &&
               (initialField == IntPtr.Zero || Field(destination) == initialField);
    }

    void CheckFocus()
    {
        if (discard || destination == IntPtr.Zero)
            return;
        if (pause.Checked || !DestinationAlive())
        {
            Stop(true);
            return;
        }
        bool focused = Focused();
        bool wasWaiting = hold.Away;
        uint stamp = InputStamp();
        bool popup = lastInput != 0 && stamp == lastInput && !Modifier() &&
                     GetForegroundWindow() != destination && !IsIconic(destination) &&
                     IsWindowVisible(destination) && IsWindowEnabled(destination);
        bool restore = hold.Observe(focused, popup, elapsed.ElapsedMilliseconds);
        if (!focused)
            submitOnDone = false;
        else if (!hold.Away)
            lastInput = stamp;
        if (wasWaiting != hold.Away)
        {
            bar.Waiting = hold.Away;
            bar.Invalidate();
            Status(hold.Away ? "buffering" : "resumed");
        }
        // One normal activation request on an unsolicited focus change. Never
        // fight Alt+Tab, a mouse click, a modal dialog or a minimized window.
        if (restore && listening && !recognitionDone)
            SetForegroundWindow(destination);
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
            Note(online ? "正在启动微信听写，稍后请再按一次。" : "正在加载本地模型，稍后请再按一次。");
            return;
        }
        high = written = bar.Count = bar.Seconds = bar.Level = 0;
        bar.Waiting = bar.Finished = false;
        hold.Reset();
        destination = target;
        destinationThread = GetWindowThreadProcessId(target, out destinationProcess);
        initialField = Field(target);
        if (!Focused())
        {
            ResetSession();
            return;
        }
        lastInput = InputStamp();
        pinnedByUs = (GetStyle(target, -20) & 8) == 0 && SetPinned(target, true);
        Status("pressed");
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
            Unpin();
            if (recognitionDone || awaitEnter)
            {
                Status("cancelled");
                ResetSession();
                return;
            }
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
        Unpin();
        hold.Reset();
        waitForField.Reset();
        recognitionDone = false;
        destinationThread = lastInput = 0;
        destinationProcess = 0;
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
            Note(online ? "微信听写已退出。可从托盘切回中英自动。" : "识别服务已退出。请运行 install.cmd 检查环境和词表。");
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
        CheckFocus();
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
            pending.Clear();
            Status("error");
            Note(line == "ERROR network" ? "微信识别连接中断，已取消回车。可从听写模式切换到中英自动。" :
                 line == "ERROR revised" ? "识别结果变动较大，请检查原文。已取消回车。" :
                 "录音未能完成，已取消发送。");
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
            recognitionDone = true;
            listening = false;
            stopping = true;
            CompleteDictation();
        }
    }
    void CompleteDictation()
    {
        Flush();
        if (!recognitionDone)
            return;
        if (!discard && pending.Length != 0)
        {
            if (!waitForField.IsRunning)
            {
                waitForField.Restart();
                if (hold.Away || !Focused())
                {
                    submitOnDone = false;
                    Unpin();
                    bar.Waiting = bar.Finished = true;
                    bar.Present(destination);
                    Status("waiting-for-field");
                    Note("已停止录音。两分钟内回到原输入框会自动补字，右击计时条可取消。");
                }
            }
            if (waitForField.Elapsed.TotalSeconds > 120)
            {
                Note("等待原输入框超时，未写入的文字已清除。");
                Stop(true);
            }
            return;
        }
        bar.Hide();
        if (submitOnDone && !discard && !hold.Away && Focused() && !Modifier() && !pause.Checked &&
            written > 0 && written == bar.Count)
        {
            submitOnDone = false;
            awaitEnter = true;
            enterDelay.Restart();
            return;
        }
        if (submitOnDone && !discard && bar.Count != 0)
            Note("文字未完全写入，已取消发送。");
        Status(discard ? "focus-lost-or-cancelled" : "ended");
        if (!discard && bar.Count == 0 && elapsed.Elapsed.TotalSeconds > 2)
            Note(high < 18 ? "未收到清晰的声音。请检查麦克风是否静音、是否对准嘴边。"
                           : "未识别到语音。请对准麦克风正常说话。");
        ResetSession();
    }
    void Flush()
    {
        if (pending.Length == 0 || discard || hold.Away || !Focused() || Modifier())
            return;
        int count = Math.Min(64, pending.Length);
        Input[] strokes = Literal(pending.ToString(0, count));
        if (strokes.Length == 0)
        {
            pending.Remove(0, count);
            return;
        }
        if (!Focused() || Modifier())
            return;
        if (SendInput((uint)strokes.Length, strokes, Marshal.SizeOf(typeof(Input))) != strokes.Length)
        {
            Stop(true);
            Note("未能写入文字，请检查输入位置或应用权限。");
        }
        else
        {
            pending.Remove(0, count);
            lastInput = InputStamp();
            bool first = written == 0;
            written += strokes.Length / 2;
            if (online && first && listening)
                Status("typing");
        }
    }
    void Tick()
    {
        CheckFocus();
        if (destination == IntPtr.Zero)
            return;
        if (awaitEnter)
        {
            if (discard || hold.Away || !Focused() || Modifier() || enterDelay.ElapsedMilliseconds > 900)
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
        if (recognitionDone)
        {
            CompleteDictation();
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
        if (stopping && finishing.Elapsed.TotalSeconds > (online ? 9 : 3))
        {
            Shutdown();
            Note("听写结束超时，已取消回车。");
            if (!pause.Checked)
                Boot();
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
        if (value.UseWeType && !Shortcuts.CloudAvailable())
            return "未找到微信联网组件，请改选本地模式。";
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

    bool Configure(bool first, string error, string suggested = null)
    {
        if (editing)
            return false;
        editing = true;
        if (listening || stopping)
            Stop(true);
        Disarm();
        tray.Visible = false;
        bool ok;
        var selection = suggested == null ? shortcuts :
            new Shortcuts(shortcuts.Dictate, shortcuts.Submit, shortcuts.ShowOnStart, suggested);
        using (var dialog = new ShortcutDialog(selection, first, NeedsSetup(), error, Apply))
            ok = dialog.ShowDialog() == DialogResult.OK;
        editing = false;
        if (!first)
        {
            tray.Visible = true;
            if (!ok)
                RestoreBindings();
            else
                Boot();
        }
        UpdateMenu();
        return ok;
    }

    void Start()
    {
        string error;
        shortcuts = Shortcuts.Load(Shortcuts.SettingsFile, out error);
        bool missing = shortcuts.UseWeType ? !Shortcuts.CloudAvailable() : NeedsSetup();
        bool configure = !File.Exists(Shortcuts.SettingsFile) || shortcuts.ShowOnStart || missing || error != null;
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
        language.Text = "听写模式 · " + Shortcuts.ModeName(shortcuts.Mode);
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
        if (mode == shortcuts.Mode)
            return;
        if (listening || stopping || awaitEnter)
        {
            Note("请先结束听写，再切换模式。");
            return;
        }
        if (mode == Shortcuts.WeTypeMode || NeedsSetup())
        {
            Configure(false, null, mode);
            return;
        }
        var changed = new Shortcuts(shortcuts.Dictate, shortcuts.Submit, shortcuts.ShowOnStart, mode);
        try
        {
            changed.Save(Shortcuts.SettingsFile);
            shortcuts = changed;
            UpdateMenu();
            Boot();
        }
        catch (Exception)
        {
            Note("未能保存听写模式，请检查设置目录权限。");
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
        foreach (string option in Shortcuts.Modes)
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
        if (!File.Exists(Engine) && !File.Exists(Shortcuts.CloudPython))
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
