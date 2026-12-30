using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class ShortcutDialog : Form
{
    static readonly Color Ink = Color.FromArgb(24, 38, 52);
    static readonly Color Muted = Color.FromArgb(83, 101, 117);
    static readonly Color Teal = Color.FromArgb(0, 113, 102);
    static readonly Color Border = Color.FromArgb(216, 225, 230);
    static readonly Color ErrorColor = Color.FromArgb(180, 53, 44);

    readonly Font ui = new Font("Microsoft YaHei UI", 14, GraphicsUnit.Pixel);
    readonly Font small = new Font("Microsoft YaHei UI", 13, GraphicsUnit.Pixel);
    readonly Font bold = new Font("Microsoft YaHei UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
    readonly Font title = new Font("Microsoft YaHei UI", 25, FontStyle.Bold, GraphicsUnit.Pixel);
    readonly Font brand = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel);
    readonly CheckBox show = new CheckBox();
    readonly Label hint, setupHint, enterHelp, languageHelp;
    readonly ChoiceButton listen, submit, language, reset, save, cancel;
    readonly bool first;
    readonly Func<Shortcuts, string> apply;
    readonly ProgressBar progress = new ProgressBar();
    readonly int footer;
    Keys dictation, enter;
    string mode;
    ChoiceButton capture;
    ContextMenuStrip choices;
    bool needsSetup, busy, failed;
    bool NeedInstall { get { return mode == Shortcuts.WeTypeMode ? !Shortcuts.CloudAvailable() : needsSetup; } }

    public ShortcutDialog(Shortcuts current, bool startup, bool install, string message, Func<Shortcuts, string> onApply)
    {
        first = startup;
        apply = onApply;
        needsSetup = install;
        footer = 523;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(560, footer + 78);
        Text = "XQC ANYTHING";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        BackColor = Color.White;
        Font = ui;
        DoubleBuffered = true;
        KeyPreview = true;
        ShowIcon = false;

        AddLabel("XQC ANYTHING", 76, 22, 240, 36, brand, Ink);
        AddLabel("听写设置", 30, 72, 400, 39, title, Ink);
        AddLabel("选择常用的鼠标按键、键盘快捷键和听写模式。", 32, 112, 504, 26, ui, Muted);

        AddLabel("开始 / 停止听写", 72, 160, 226, 25, bold, Ink);
        AddLabel("再按一次停止，保留已输入的文字。", 72, 186, 238, 22, small, Muted);
        AddLabel("回车发送", 72, 241, 226, 25, bold, Ink);
        enterHelp = AddLabel("", 72, 267, 238, 22, small, Muted);
        listen = AddButton("", 320, 162, 208, 44, false, true, 0);
        submit = AddButton("", 320, 243, 208, 44, false, true, 1);
        listen.AccessibleDescription = "开始或停止听写的按键";
        submit.AccessibleDescription = "回车发送的按键";
        listen.Click += delegate { OpenChoices(listen); };
        submit.Click += delegate { OpenChoices(submit); };

        AddLabel("听写模式", 72, 322, 226, 25, bold, Ink);
        languageHelp = AddLabel("", 72, 348, 245, 22, small, Muted);
        mode = current.Mode;
        language = AddButton("", 320, 324, 208, 44, false, true, 2);
        language.AccessibleDescription = "听写模式";
        language.Click += delegate { OpenChoices(language); };
        show.Text = "每次启动时显示此窗口";
        show.SetBounds(33, 394, 308, 27);
        show.Checked = current.ShowOnStart;
        show.ForeColor = Ink;
        show.TabIndex = 3;
        show.Cursor = Cursors.Hand;
        Controls.Add(show);
        var website = new LinkLabel {
            Text = "微信输入法官网（可选）", LinkColor = Teal, ActiveLinkColor = Teal,
            LinkBehavior = LinkBehavior.HoverUnderline, TextAlign = ContentAlignment.MiddleRight,
            TabIndex = 7, Font = small
        };
        website.SetBounds(352, 394, 176, 27);
        website.LinkClicked += delegate {
            try { Process.Start(new ProcessStartInfo("https://z.weixin.qq.com/") { UseShellExecute = true }); }
            catch { RefreshChoices("请在浏览器中打开 https://z.weixin.qq.com/"); }
        };
        Controls.Add(website);
        hint = AddLabel("", 32, 424, 500, 29, small, Muted);

        setupHint = AddLabel("", 32, 459, 496, 36, small, Teal);
        progress.Style = ProgressBarStyle.Marquee;
        progress.SetBounds(32, 499, 496, 5);
        progress.Visible = false;
        Controls.Add(progress);
        reset = AddButton("恢复默认", 425, 22, 103, 34, false, false, 6);
        cancel = AddButton(first ? "退出" : "取消", 279, footer + 18, 99, 42, false, false, 5);
        save = AddButton(install ? "安装并启用" : first ? "保存并启用" : "保存修改",
                         390, footer + 18, 138, 42, true, false, 4);
        cancel.BackColor = save.BackColor = Color.FromArgb(247, 250, 250);
        reset.Click += delegate {
            failed = false;
            dictation = Shortcuts.Defaults.Dictate;
            enter = Shortcuts.Defaults.Submit;
            mode = Shortcuts.Defaults.Mode;
            EndCapture();
        };
        cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
        save.Click += delegate { Commit(); };
        CancelButton = cancel;
        AcceptButton = save;
        dictation = current.Dictate;
        enter = current.Submit;
        RefreshChoices(message);
        Deactivate += delegate { if (capture != null) EndCapture(); };
    }

    Label AddLabel(string text, int x, int y, int width, int height, Font font, Color color)
    {
        var label = new Label { Text = text, Font = font, ForeColor = color,
            TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoSize = false };
        label.SetBounds(x, y, width, height);
        Controls.Add(label);
        return label;
    }

    ChoiceButton AddButton(string text, int x, int y, int width, int height, bool primary, bool picker, int tab)
    {
        var button = new ChoiceButton { Text = text, Primary = primary, Picker = picker, Font = primary ? bold : ui,
            Cursor = Cursors.Hand, TabIndex = tab, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        button.FlatAppearance.BorderSize = 0;
        button.SetBounds(x, y, width, height);
        Controls.Add(button);
        return button;
    }

    Shortcuts Selection { get { return new Shortcuts(dictation, enter, show.Checked, mode); } }

    void RefreshChoices(string error)
    {
        listen.Text = capture == listen ? "请按下快捷键…" : Shortcuts.Name(dictation);
        submit.Text = capture == submit ? "请按下快捷键…" : Shortcuts.Name(enter);
        enterHelp.Text = enter == Keys.None ? "听写结束后，手动发送文字。" : "听写中会先停止，空闲时直接回车。";
        language.Text = Shortcuts.ModeName(mode);
        languageHelp.Text = mode == Shortcuts.WeTypeMode ? "边说边写入光标处，语音发往腾讯。" :
            mode == "en" ? "适合连续说英语，使用英文模型。" :
            mode == "fast" ? "使用原双语模型，优先快速出字。" : "适合中文夹英文和整句英文。";
        if (!busy && !failed)
        {
            save.Text = NeedInstall ? "安装并启用" : first ? "保存并启用" : "保存修改";
            setupHint.ForeColor = Teal;
            setupHint.Text = mode == Shortcuts.WeTypeMode ?
                (NeedInstall ? "首次启用将从 GitHub 下载并校验第三方识别组件。无需另装输入法。" :
                               "使用第三方客户端直连腾讯。可随时在托盘切回本地模式。") :
                (NeedInstall ? "本地模式需 Python 3.11 x64，将下载依赖和约 273 MB 模型。" :
                               "在本机离线识别，语音不会发往联网服务。");
        }
        listen.Recording = capture == listen;
        submit.Recording = capture == submit;
        reset.Enabled = !busy;
        listen.Enabled = submit.Enabled = language.Enabled = show.Enabled = !busy;
        save.Enabled = !busy && capture == null && Selection.Error == null;
        cancel.Enabled = !busy;
        if (capture == null && error == null)
            error = Selection.Error;
        hint.ForeColor = error != null ? ErrorColor : capture != null ? Teal : Muted;
        hint.Text = error ?? (busy ? "安装完成后自动启用，可先将窗口最小化。" : capture != null ?
            "按 F1–F11，或 Ctrl / Alt 加字母或数字。按 Esc 取消录入。" :
            mode == Shortcuts.WeTypeMode ? "仅在听写时直连微信语音服务，不用剪贴板或文字整理。" :
            "以后可以双击系统托盘图标，随时更改按键。");
        listen.Invalidate();
        submit.Invalidate();
    }

    void Pick(ChoiceButton which, Keys value)
    {
        if (which == listen)
            dictation = value;
        else
            enter = value;
        EndCapture();
        which.Focus();
    }

    void OpenChoices(ChoiceButton which)
    {
        EndCapture();
        if (choices != null)
            choices.Dispose();
        choices = BuildChoices(which);
        choices.Show(which, new Point(0, which.Height + 3));
    }

    ContextMenuStrip BuildChoices(ChoiceButton which)
    {
        var menu = new ContextMenuStrip { Font = ui, ShowImageMargin = false, ShowCheckMargin = true,
            AutoSize = false, BackColor = Color.White, ForeColor = Ink };
        if (which == language)
        {
            foreach (string option in Shortcuts.Modes)
            {
                string value = option;
                var item = new ToolStripMenuItem(Shortcuts.ModeName(value)) {
                    Checked = value == mode, AutoSize = false, Size = new Size(which.Width-2, 34) };
                item.Click += delegate { mode = value; failed = false; RefreshChoices(null); language.Focus(); };
                menu.Items.Add(item);
            }
            menu.Size = new Size(which.Width, 12 + 34 * Shortcuts.Modes.Length);
            return menu;
        }
        Keys current = which == listen ? dictation : enter;
        foreach (Keys value in new[] { Keys.XButton1, Keys.XButton2, Keys.MButton, Keys.None })
        {
            if (value == Keys.None && which == listen)
                continue;
            Keys itemKey = value;
            var item = new ToolStripMenuItem(Shortcuts.Name(value)) { Checked = current == value };
            item.Click += delegate { Pick(which, itemKey); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var keyboard = new ToolStripMenuItem("录入键盘快捷键…") { Checked = Shortcuts.Keyboard(current) };
        keyboard.Click += delegate {
            capture = which;
            which.Focus();
            RefreshChoices(null);
        };
        menu.Items.Add(keyboard);
        int height = 12;
        foreach (ToolStripItem item in menu.Items)
        {
            item.AutoSize = false;
            item.Size = new Size(which.Width - 2, item is ToolStripSeparator ? 7 : 34);
            height += item.Height;
        }
        menu.Size = new Size(which.Width, height);
        return menu;
    }

    void EndCapture()
    {
        capture = null;
        RefreshChoices(null);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (capture == null)
            return base.ProcessCmdKey(ref msg, keyData);
        Keys code = keyData & Keys.KeyCode;
        if (code == Keys.Escape || code == Keys.Tab)
            EndCapture();
        else if (Shortcuts.Keyboard(keyData))
            Pick(capture, keyData);
        else if (code != Keys.ControlKey && code != Keys.Menu && code != Keys.ShiftKey)
            RefreshChoices("请用 F1–F11，或 Ctrl / Alt 加字母或数字。按 Esc 取消。");
        return true;
    }

    void Commit()
    {
        if (!save.Enabled || busy)
            return;
        if (NeedInstall)
        {
            BeginSetup();
            return;
        }
        string error = apply(Selection);
        if (error != null)
        {
            RefreshChoices(error);
            return;
        }
        DialogResult = DialogResult.OK;
    }

    // The downloadable Windows build opens before any Python dependencies are needed.
    // Installation starts only after the user clicks the explicit install button.
    void BeginSetup()
    {
        bool cloud = mode == Shortcuts.WeTypeMode;
        busy = true;
        failed = false;
        progress.Visible = true;
        save.Text = "安装中…";
        RefreshChoices(null);
        setupHint.ForeColor = Teal;
        setupHint.Text = cloud ? "正在下载并校验联网识别组件…" : "正在准备本地识别环境并安装依赖…";
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        var setup = new Process();
        bool prepared = cloud && File.Exists(Shortcuts.CloudPython);
        string executable = prepared ? Shortcuts.CloudPython : Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string args = prepared ? "-I -B -X utf8 setup_wechat.py" :
                      "/d /c install.cmd --prepare" + (cloud ? " --wechat" : "");
        setup.StartInfo = new ProcessStartInfo(executable, args) {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        setup.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) {
            string line = e.Data;
            if (line == null) return;
            string status = null;
            if (line.StartsWith("Checking WeType"))
                status = "正在检查联网识别组件…";
            else if (line.StartsWith("Downloading ") && line.Contains(".onnx"))
                status = "正在下载本地识别模型…";
            else if (line.Trim().EndsWith(" MiB"))
                status = "正在下载识别模型，当前文件已下载 " + line.Trim();
            else if (line.StartsWith("Checking input"))
                status = "正在检查按键和语音组件…";
            if (status != null)
                BeginInvoke((Action)delegate { setupHint.Text = status; });
        };
        setup.ErrorDataReceived += delegate {};
        try
        {
            setup.Start();
            setup.BeginOutputReadLine();
            setup.BeginErrorReadLine();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                setup.WaitForExit();
                bool ok = setup.ExitCode == 0;
                setup.Dispose();
                BeginInvoke((Action)delegate { SetupFinished(ok); });
            });
        }
        catch (Exception)
        {
            setup.Dispose();
            SetupFinished(false);
        }
    }

    void SetupFinished(bool ok)
    {
        busy = false;
        progress.Visible = false;
        bool cloud = mode == Shortcuts.WeTypeMode;
        if (cloud)
            ok = ok && Shortcuts.CloudAvailable();
        else
            needsSetup = !ok;
        failed = !ok;
        save.Text = ok ? "保存并启用" : "重新安装";
        setupHint.Text = ok ? "语音组件已就绪。" : cloud ?
            "安装失败。请检查网络并完整解压，或运行 install.cmd --wechat 查看错误。" :
            "请检查 Python 3.11 与网络，或退出后运行 install.cmd 查看错误。";
        setupHint.ForeColor = ok ? Teal : ErrorColor;
        RefreshChoices(null);
        if (ok)
            Commit();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            WindowState = FormWindowState.Minimized;
        }
        base.OnFormClosing(e);
    }

    static GraphicsPath Rounded(RectangleF box, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(box.Left, box.Top, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static void PaintMark(Graphics g)
    {
        using (var path = Rounded(new RectangleF(0, 0, 36, 36), 10))
        using (var brush = new SolidBrush(Teal))
            g.FillPath(brush, path);
        using (var wave = new Pen(Color.White, 2.7f))
        {
            wave.StartCap = wave.EndCap = LineCap.Round;
            int[] bars = { 3, 7, 11, 6, 3 };
            for (int i = 0; i < bars.Length; i++)
                g.DrawLine(wave, 8 + i * 5, 18 - bars[i], 8 + i * 5, 18 + bars[i]);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    public static Icon TrayIcon()
    {
        using (var bitmap = new Bitmap(36, 36))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            PaintMark(graphics);
            IntPtr handle = bitmap.GetHicon();
            try { return (Icon)Icon.FromHandle(handle).Clone(); }
            finally { DestroyIcon(handle); }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(32, 22);
        PaintMark(g);
        g.ResetTransform();
        using (var fill = new SolidBrush(Color.FromArgb(247, 250, 250)))
            g.FillRectangle(fill, 0, footer, Width, 78);
        using (var rule = new Pen(Color.FromArgb(228, 234, 236)))
        {
            g.DrawLine(rule, 32, 224, 528, 224);
            g.DrawLine(rule, 32, 305, 528, 305);
            g.DrawLine(rule, 0, footer, Width, footer);
        }
        using (var pen = new Pen(Teal, 2.1f))
        using (var mic = Rounded(new RectangleF(40, 168, 10, 17), 5))
        {
            pen.StartCap = pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            g.DrawPath(pen, mic);
            g.DrawArc(pen, 35, 170, 20, 20, 0, 180);
            g.DrawLine(pen, 45, 191, 45, 195);
            g.DrawLine(pen, 40, 195, 50, 195);
            g.DrawLines(pen, new[] { new Point(55, 255), new Point(55, 266), new Point(35, 266) });
            g.DrawLines(pen, new[] { new Point(42, 259), new Point(35, 266), new Point(42, 273) });
            g.DrawEllipse(pen, 34, 334, 22, 22);
            g.DrawEllipse(pen, 40, 334, 10, 22);
            g.DrawLine(pen, 34, 345, 56, 345);
        }
    }

    sealed class ChoiceButton : Button
    {
        public bool Primary, Picker, Recording;
        bool hover;
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            Color fill = Primary ? (hover ? Color.FromArgb(0, 91, 82) : Teal) :
                (Recording || hover ? Color.FromArgb(237, 248, 245) : Color.White);
            Color text = Primary ? Color.White : (Recording ? Teal : Ink);
            if (!Enabled)
            {
                fill = Primary ? Color.FromArgb(139, 174, 171) : Color.FromArgb(247, 249, 250);
                if (!Primary) text = Color.FromArgb(137, 150, 157);
            }
            using (var shape = Rounded(new RectangleF(1, 1, Width - 2, Height - 2), 8))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(Recording || hover || Focused ? Teal : Border, Focused ? 1.8f : 1))
            {
                g.FillPath(brush, shape);
                if (!Primary) g.DrawPath(pen, shape);
            }
            var area = Picker ? new Rectangle(14, 0, Width - 42, Height) : ClientRectangle;
            TextRenderer.DrawText(g, Text, Font, area, text,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | (Picker ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter));
            if (Picker)
            {
                using (var pen = new Pen(Muted, 1.7f))
                    g.DrawLines(pen, new[] { new Point(Width-26, Height/2-2), new Point(Width-21, Height/2+3),
                                            new Point(Width-16, Height/2-2) });
            }
            if (Primary && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -5, -5), text, fill);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            if (choices != null)
                choices.Dispose();
            ui.Dispose(); small.Dispose(); bold.Dispose(); title.Dispose(); brand.Dispose();
        }
    }
}
