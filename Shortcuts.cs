using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal enum InputAction { None, Dictate, Submit }

// Never infer a new destination. Resume only after the original field has
// remained active for two timer ticks, to avoid writing during focus churn.
internal sealed class FocusHold
{
    public bool Away { get; private set; }
    long backAt = -1;

    public bool Observe(bool focused, bool unsolicited, long ms)
    {
        if (!focused)
        {
            bool restore = !Away && unsolicited;
            Away = true;
            backAt = -1;
            return restore;
        }
        if (Away)
        {
            if (backAt < 0 || ms < backAt)
                backAt = ms;
            if (ms - backAt >= 160)
                Reset();
        }
        return false;
    }

    public void Reset()
    {
        Away = false;
        backAt = -1;
    }
}

internal sealed class Shortcuts
{
    public readonly Keys Dictate, Submit;
    public readonly bool ShowOnStart;
    public readonly string Mode;
    public const string WeTypeMode = "wetype";
    public bool UseWeType { get { return Mode == WeTypeMode; } }
    public static readonly string[] Modes = { "auto", "en", "fast", WeTypeMode };
    public static readonly Shortcuts Defaults = new Shortcuts(Keys.XButton1, Keys.XButton2, false, WeTypeMode);
    public static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XQC-ANYTHING", "shortcuts.ini");

    public static string CloudPython
    {
        get {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string embedded = Path.Combine(dir, @"cloud-runtime\python.exe");
            return File.Exists(embedded) ? embedded : Path.Combine(dir, @"runtime\Scripts\python.exe");
        }
    }

    public static bool CloudAvailable()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        string provider = Path.Combine(Path.GetDirectoryName(SettingsFile), "wetype-client");
        return File.Exists(Path.Combine(dir, "wetype_stream.py")) &&
               File.Exists(CloudPython) &&
               File.Exists(Path.Combine(provider, "api_wetype.py")) &&
               File.Exists(Path.Combine(provider, "api_common.py")) &&
               File.Exists(Path.Combine(provider, "opus.dll"));
    }

    public Shortcuts(Keys dictate, Keys submit, bool show, string mode = "auto")
    {
        Dictate = dictate;
        Submit = submit;
        ShowOnStart = show;
        Mode = mode;
    }

    public static string ModeName(string mode)
    {
        if (mode == WeTypeMode)
            return "微信语音 · 联网直输";
        return mode == "en" ? "English · 纯英语" : mode == "fast" ? "双语快速" : "中英自动";
    }

    public static bool Mouse(Keys key)
    {
        return key == Keys.XButton1 || key == Keys.XButton2 || key == Keys.MButton;
    }

    // Keep unmodified typing keys, Windows shortcuts and common system keys available.
    public static bool Keyboard(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        Keys modifiers = key & Keys.Modifiers;
        if ((modifiers & ~(Keys.Control | Keys.Shift | Keys.Alt)) != 0)
            return false;
        if (code == Keys.F12 || key == (Keys.Alt | Keys.F4))
            return false;
        if (code >= Keys.F1 && code <= Keys.F24)
            return true;
        return (key & (Keys.Control | Keys.Alt)) != 0 &&
               ((code >= Keys.A && code <= Keys.Z) || (code >= Keys.D0 && code <= Keys.D9));
    }

    public string Error
    {
        get
        {
            if (!Mouse(Dictate) && !Keyboard(Dictate))
                return "请选择一个听写按键。";
            if (Submit != Keys.None && !Mouse(Submit) && !Keyboard(Submit))
                return "请选择有效的回车按键。";
            if (Dictate == Submit)
                return "听写和回车不能使用同一个按键，请更换其中一个。";
            if (Array.IndexOf(Modes, Mode) < 0)
                return "请选择听写模式。";
            return null;
        }
    }

    public InputAction For(Keys key)
    {
        if (key == Keys.None)
            return InputAction.None;
        if (key == Dictate)
            return InputAction.Dictate;
        return key == Submit ? InputAction.Submit : InputAction.None;
    }

    public static string Name(Keys key)
    {
        switch (key)
        {
            case Keys.XButton1: return "鼠标后侧键";
            case Keys.XButton2: return "鼠标前侧键";
            case Keys.MButton: return "鼠标中键";
            case Keys.None: return "不绑定";
        }
        Keys code = key & Keys.KeyCode;
        string name = (code >= Keys.D0 && code <= Keys.D9) ? ((int)code - (int)Keys.D0).ToString() : code.ToString();
        return ((key & Keys.Control) != 0 ? "Ctrl + " : "") +
               ((key & Keys.Alt) != 0 ? "Alt + " : "") +
               ((key & Keys.Shift) != 0 ? "Shift + " : "") + name;
    }

    public static Shortcuts Load(string file, out string error)
    {
        error = null;
        if (!File.Exists(file))
            return Defaults;
        try
        {
            string[] lines = File.ReadAllLines(file, Encoding.UTF8);
            Keys dictate, submit;
            bool show;
            if ((lines.Length == 3 || (lines.Length == 4 && lines[3].StartsWith("mode="))) && lines[0].StartsWith("dictate=") &&
                lines[1].StartsWith("submit=") && lines[2].StartsWith("show=") &&
                Enum.TryParse(lines[0].Substring(8), out dictate) &&
                Enum.TryParse(lines[1].Substring(7), out submit) &&
                bool.TryParse(lines[2].Substring(5), out show))
            {
                var result = new Shortcuts(dictate, submit, show, lines.Length == 4 ? lines[3].Substring(5) : "auto");
                if (result.Error == null)
                    return result;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        error = "无法读取原来的设置，请重新选择并保存。";
        return Defaults;
    }

    public void Save(string file)
    {
        if (Error != null)
            throw new InvalidDataException(Error);
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temp, new[] { "dictate=" + Dictate, "submit=" + Submit, "show=" + ShowOnStart, "mode=" + Mode },
                               new UTF8Encoding(false));
            if (File.Exists(file))
                File.Replace(temp, file, null);
            else
                File.Move(temp, file);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}

// Windows only notifies this window about registered shortcuts. Releasing
// them on pause returns the keys to the foreground application.
internal sealed class HotkeyControl : Control
{
    const int WM_HOTKEY = 0x0312, MOD_NOREPEAT = 0x4000;
    const int DictateId = 1, SubmitId = 2;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int code);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    public Action<InputAction> Pressed;
    Shortcuts active;

    static int Modifiers(Keys key)
    {
        return ((key & Keys.Alt) != 0 ? 1 : 0) | ((key & Keys.Control) != 0 ? 2 : 0) |
               ((key & Keys.Shift) != 0 ? 4 : 0);
    }

    bool Register(int id, Keys key)
    {
        return !Shortcuts.Keyboard(key) ||
               RegisterHotKey(Handle, id, MOD_NOREPEAT | Modifiers(key), (int)(key & Keys.KeyCode));
    }

    public string Bind(Shortcuts value)
    {
        ReleaseKeys();
        if (value.Error != null)
            return value.Error;
        if (!Register(DictateId, value.Dictate))
            return Conflict(value.Dictate);
        if (!Register(SubmitId, value.Submit))
        {
            if (Shortcuts.Keyboard(value.Dictate))
                UnregisterHotKey(Handle, DictateId);
            return Conflict(value.Submit);
        }
        active = value;
        return null;
    }

    static string Conflict(Keys key)
    {
        return Shortcuts.Name(key) + " 已被占用或由系统保留，请换一个按键。";
    }

    public void ReleaseKeys()
    {
        if (active == null)
            return;
        if (Shortcuts.Keyboard(active.Dictate))
            UnregisterHotKey(Handle, DictateId);
        if (Shortcuts.Keyboard(active.Submit))
            UnregisterHotKey(Handle, SubmitId);
        active = null;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            if (active != null && Pressed != null && (m.WParam == (IntPtr)DictateId || m.WParam == (IntPtr)SubmitId))
            {
                Keys key = m.WParam == (IntPtr)DictateId ? active.Dictate : active.Submit;
                int data = unchecked((int)m.LParam.ToInt64());
                if (Shortcuts.Keyboard(key) && ((data >> 16) & 0xffff) == (int)(key & Keys.KeyCode) &&
                    (data & 15) == Modifiers(key))
                    Pressed(active.For(key));
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ReleaseKeys();
        base.Dispose(disposing);
    }
}
