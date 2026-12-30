using System;
using System.IO;
using System.Windows.Forms;

internal static class ShortcutTests
{
    static void Require(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }

    static void TestStorage(string file)
    {
        string error;
        Require(Shortcuts.Load(file, out error) == Shortcuts.Defaults && error == null, "First launch");
        Require(Shortcuts.Defaults.UseWeType && Shortcuts.Defaults.Dictate == Keys.XButton1 &&
                Shortcuts.Defaults.Submit == Keys.XButton2, "New users start with direct WeType and both side buttons");
        var keys = new Shortcuts(Keys.Control | Keys.Shift | Keys.D, Keys.None, false, "en");
        keys.Save(file);
        var saved = Shortcuts.Load(file, out error);
        Require(error == null && saved.Dictate == keys.Dictate && saved.Submit == Keys.None &&
                !saved.ShowOnStart && saved.Mode == "en", "Persist language, a keyboard shortcut and no Enter");
        var online = new Shortcuts(Keys.XButton1, Keys.XButton2, false, Shortcuts.WeTypeMode);
        online.Save(file);
        var restored = Shortcuts.Load(file, out error);
        Require(error == null && restored.UseWeType && !restored.ShowOnStart &&
                restored.For(Keys.XButton1) == InputAction.Dictate &&
                restored.For(Keys.XButton2) == InputAction.Submit, "WeType keeps both buttons");
        File.WriteAllLines(file, new[] { "dictate=XButton2", "submit=None", "show=False" });
        var legacy = Shortcuts.Load(file, out error);
        Require(error == null && legacy.Mode == "auto" && legacy.Dictate == Keys.XButton2 &&
                legacy.Submit == Keys.None && !legacy.ShowOnStart, "Preserve v1.1 shortcuts");
        Require(saved.For(Keys.None) == InputAction.None && saved.For(Keys.XButton2) == InputAction.None,
                "Disabled Enter does not bind anything");
        Require(Shortcuts.Name(saved.Dictate) == "Ctrl + Shift + D", "Format a keyboard shortcut");
        Require(new Shortcuts(Keys.XButton2, Keys.XButton2, true).Error != null, "Reject duplicate keys");
        Require(!Shortcuts.Keyboard(Keys.D) && !Shortcuts.Keyboard(Keys.Alt | Keys.F4) &&
                !Shortcuts.Keyboard(Keys.F12), "Keep typing and reserved keys available");
        Require(Shortcuts.Keyboard(Keys.F8) && Shortcuts.Keyboard(Keys.Alt | Keys.D5), "Accept valid keys");

        new Shortcuts(Keys.XButton2, Keys.MButton, true).Save(file);
        saved = Shortcuts.Load(file, out error);
        Require(saved.For(Keys.MButton) == InputAction.Submit && saved.For(Keys.XButton1) == InputAction.None &&
                saved.For(Keys.XButton2) == InputAction.Dictate && saved.ShowOnStart, "Replace a binding");
        File.WriteAllLines(file, new[] { "dictate=XButton1", "submit=XButton1", "show=False" });
        Require(Shortcuts.Load(file, out error) == Shortcuts.Defaults && error != null, "Invalid settings reopen setup");
    }

    static void TestRegistration()
    {
        // Reserve two rarely used combinations briefly. No keyboard events are generated.
        const Keys chord = Keys.Alt | Keys.Shift | Keys.Control;
        var first = new Shortcuts(chord | Keys.F23, Keys.None, false);
        var second = new Shortcuts(chord | Keys.F24, Keys.None, false);
        using (var a = new HotkeyControl())
        using (var b = new HotkeyControl())
        {
            a.Pressed = b.Pressed = delegate { throw new InvalidOperationException("Unexpected hotkey"); };
            Require(a.Bind(first) == null, "Register a shortcut");
            Require(b.Bind(new Shortcuts(second.Dictate, first.Dictate, true)) != null, "Detect a collision");
            Require(a.Bind(second) == null, "Failed registration releases the other shortcut");
            Require(b.Bind(first) == null, "Changing a binding releases the old shortcut");
            a.ReleaseKeys();
            Require(b.Bind(second) == null, "Pausing frees the shortcut");
        }
    }

    static void TestFocusHold()
    {
        var hold = new FocusHold();
        Require(!hold.Away && !hold.Observe(true, false, 0), "Initial field");
        Require(hold.Observe(false, true, 100) && hold.Away, "Popup pauses typing but keeps dictation");
        Require(!hold.Observe(false, true, 200) && hold.Away, "Only one activation request");
        hold.Observe(true, false, 400);
        Require(hold.Away, "Do not type on a brief focus flicker");
        hold.Observe(false, false, 500);
        hold.Observe(true, false, 700);
        hold.Observe(true, false, 859);
        Require(hold.Away, "Focus must be stable before replay");
        hold.Observe(true, false, 860);
        Require(!hold.Away, "Resume input");
        Require(!hold.Observe(false, false, 1100) && hold.Away, "Do not fight an intentional switch");
        hold.Reset();
        Require(!hold.Away, "No stale pause in the next session");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            TestStorage(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shortcuts.ini"));
            TestRegistration();
            TestFocusHold();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
