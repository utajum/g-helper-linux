namespace GHelper.Linux.Speech;

/// <summary>
/// The key of the desktop shortcut, from the text the desktop shows for it ("F7",
/// "Meta+F12"): whether it holds a modifier, and the evdev code of a plain key.
/// </summary>
internal static class ShortcutTrigger
{
    private static readonly string[] Modifiers = ["Ctrl", "Control", "Alt", "Shift", "Meta", "Super"];

    /// <summary>The key includes a modifier, so typing while it is held would fire shortcuts.</summary>
    internal static bool HasModifier(string? trigger) =>
        trigger != null && Modifiers.Any(m => trigger.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>The evdev code of a key without modifiers ("F7", "Pause"), whose own release
    /// can end dictation; null for other keys.</summary>
    internal static ushort? KeyCode(string? trigger) => trigger == null || HasModifier(trigger) ? null : trigger switch
    {
        _ when trigger.Length is 2 or 3 && trigger[0] == 'F' && int.TryParse(trigger[1..], out int n) && n is >= 1 and <= 24 =>
            (ushort)(n <= 10 ? 58 + n : n <= 12 ? 76 + n : 170 + n),
        "Pause" => 119,
        "Print" => 99,
        "Insert" => 110,
        "Menu" => 127,
        "ScrollLock" => 70,
        _ => null,
    };
}
