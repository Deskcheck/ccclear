namespace Ccclear;

/// <summary>One key press (down and up) for the console input buffer.</summary>
internal readonly record struct KeyStroke(char Char, ushort VirtualKey, bool Ctrl)
{
    /// <summary>
    /// One deletion round: Ctrl+K and Ctrl+U empty the cursor's line on both sides, Backspace joins it to the
    /// line above, Delete joins the line below. Never Escape (it interrupts a session that just woke up).
    /// </summary>
    public static readonly KeyStroke[] DeleteRound =
    [
        new('\x0B', 0x4B, true),
        new('\x15', 0x55, true),
        new('\b', 0x08, false),
        new('\0', 0x2E, false),
    ];

    public static readonly KeyStroke Enter = new('\r', 0x0D, false);

    /// <summary>End: moves the cursor to the end of its line and changes no text.</summary>
    public static readonly KeyStroke End = new('\0', 0x23, false);

    /// <summary>Plain characters; only the ones a command name uses.</summary>
    public static KeyStroke[] Text(string text) => text.Select(Of).ToArray();

    static KeyStroke Of(char c) => c switch
    {
        >= 'a' and <= 'z' => new(c, (ushort)char.ToUpperInvariant(c), false),
        '/' => new(c, 0xBF, false), // VK_OEM_2 on a US layout; the TUI reads the character, not the key
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "only a-z and '/'"),
    };
}
