namespace GHelper.Linux.Peripherals.Keyboard;

/// <summary>
/// Key shortcuts that a key can send, stored on the keyboard as a macro.
/// Code is an id for the config only; the keyboard gets the keys.
/// </summary>
public static class KeyboardShortcuts
{
    public sealed record Shortcut(ushort Code, string Name, ushort[] Keys);

    private static ushort K(string name) => AuraKeyboardLayouts.Keys[name];

    public static readonly Shortcut[] All =
    [
        new(0xC101, "Copy (Ctrl + C)", [K("Ctrl"), K("C")]),
        new(0xC102, "Paste (Ctrl + V)", [K("Ctrl"), K("V")]),
        new(0xC103, "Cut (Ctrl + X)", [K("Ctrl"), K("X")]),
        new(0xC104, "Undo (Ctrl + Z)", [K("Ctrl"), K("Z")]),
        new(0xC105, "Select All (Ctrl + A)", [K("Ctrl"), K("A")]),
        new(0xC106, "Alt + Tab", [K("Alt"), K("Tab")]),
        new(0xC107, "Alt + F4", [K("Alt"), K("F4")]),
        new(0xC108, "Win + D", [K("Win"), K("D")]),
        new(0xC109, "Win + L", [K("Win"), K("L")]),
        new(0xC10A, "Ctrl + Shift + Esc", [K("Ctrl"), K("Shift"), K("Esc")]),
        new(0xC10B, "Win + PrtSc", [K("Win"), K("PrtSc")]),
        new(0xC10C, "Win + Shift + S", [K("Win"), K("Shift"), K("S")]),
    ];
}
