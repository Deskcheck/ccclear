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

    /// <summary>Plain characters; only the ones a command uses (Arguments.CommandError).</summary>
    public static KeyStroke[] Text(string text) => text.Select(Of).ToArray();

    static KeyStroke Of(char c) => c switch
    {
        >= 'a' and <= 'z' => new(c, (ushort)char.ToUpperInvariant(c), false),
        >= 'A' and <= 'Z' or >= '0' and <= '9' => new(c, c, false),
        ' ' => new(c, 0x20, false),
        // the OEM keys of a US layout; the TUI reads the character, not the key (measured: '-' and ':' typed so)
        '/' => new(c, 0xBF, false),
        '-' or '_' => new(c, 0xBD, false),
        ':' => new(c, 0xBA, false),
        '.' => new(c, 0xBE, false),
        ',' => new(c, 0xBC, false),
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "only letters, digits, space and / - _ : . ,"),
    };
}
