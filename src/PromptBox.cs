using System.Text.RegularExpressions;

namespace Ccclear;

/// <summary>
/// The Claude Code input box as the console shows it (Claude Code 2.1.332, measured): the rows between the last
/// all-'─' rule of the window and the rule above it (that one may carry the session's name), the first starting
/// with "❯". The text colours are VT and do not reach the legacy attributes, so an empty box (a placeholder) cannot be told from a draft on screen: the deletion rounds
/// judge it by layout, and the box showing exactly what the helper typed is the proof.
/// </summary>
internal sealed record PromptBox(IReadOnlyList<string> Rows, int CursorColumn, bool CursorInBox, bool CursorOnFirstRow = true)
{
    const char Rule = '─';
    public const string Prompt = "❯";

    public int Height => Rows.Count;

    /// <summary>The box in a window's rows (top to bottom) with the cursor's window row and column; null when no box is shown.</summary>
    public static PromptBox? Find(IReadOnlyList<string> window, int cursorRow, int cursorColumn) =>
        Locate(window, out var top, out var bottom) is { } rows
            ? new PromptBox(rows, cursorColumn, cursorRow > top && cursorRow < bottom, cursorRow == top + 1)
            : null;

    internal static IReadOnlyList<string>? Locate(IReadOnlyList<string> window, out int top, out int bottom)
    {
        top = bottom = -1;
        int width = window.Count == 0 ? 0 : window.Max(r => r.Length);
        // the bottom rule is the last plain rule (only the top rule carries a name, so a named row below the box is
        // not the box's); the top rule is the nearest rule above it, plain or named
        for (int i = window.Count - 1; i >= 0 && bottom < 0; i--)
            if (IsRule(window[i], width)) bottom = i;
        for (int i = bottom - 1; i >= 0 && top < 0; i--)
            if (IsRule(window[i], width) || IsNamedRule(window[i], width)) top = i;
        if (bottom < 0 || top < 0) { top = bottom = -1; return null; }
        if (bottom - top < 2) return null;
        var rows = new List<string>();
        for (int i = top + 1; i < bottom; i++) rows.Add(window[i]);
        return rows[0].StartsWith(Prompt, StringComparison.Ordinal) ? rows : null;
    }

    // A rule is all '─' and as wide as the widest row (a draft of box-drawing characters is shorter than the window).
    static bool IsRule(string row, int width) => row.Length >= 20 && row.Length >= width - 1 && row.All(c => c == Rule);

    // A session with a name (/rename) draws it inside the box's top rule, near the right end (measured on
    // Windows Terminal, 209 columns: 187 x '─', " демо - разбор логов ", '─', and 195 x '─', " demo review ", '─' in
    // tests/screens/wt-named-empty.txt). So a named rule takes the window's width on screen (in chars, or in
    // cells, see Cells), begins with '─' (any number: a long name in a narrow window leaves few), ends with '─', and
    // holds one " name " with no '─' in it.
    static readonly Regex NamedRule = new("^─+ [^─]*[^─ ] ─+$", RegexOptions.CultureInvariant);

    static bool IsNamedRule(string row, int width) =>
        Cells(row) >= width - 1 && NamedRule.IsMatch(row);

    // The cells a row takes on screen, a wide (East Asian) character two. Cells is never below the row's length, so
    // a row read back one char per cell passes as before. Whether the console reads a wide character back as one char
    // or as two is not measured; when it is read back as two, Cells counts it twice more and a named row up to that
    // many cells short also passes (the box still needs the "❯" row and the cursor). Emoji in
    // a name are not supported: one in the BMP or any outside it passes, two or more in the BMP give "no input box".
    static int Cells(string row) => row.Sum(c => Wide(c) ? 2 : 1);

    static bool Wide(char c) =>
        c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\u303E' or >= '\u3041' and <= '\u33FF'
            or >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF' or >= '\uA000' and <= '\uA4CF'
            or >= '\uAC00' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE4F'
            or >= '\uFF00' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6' or >= '\uFE10' and <= '\uFE19'
            or >= '\uA960' and <= '\uA97F' or >= '\uFE50' and <= '\uFE6B';

    /// <summary>
    /// The box holds a draft, judged by the cursor (the text cannot tell: a placeholder is drawn in a colour that does
    /// not reach the console, see the header): a placeholder leaves the cursor on the box's first row right after
    /// "❯ " (measured: tests/screens/conhost-empty.txt and conhost-empty-other-placeholder.txt), typed text moves it
    /// past the text (conhost-vim-insert-draft.txt). A draft whose cursor was moved back to its very start (Home) is
    /// not seen here: with --leave-draft ClearFlow sends End first, which moves such a cursor past the text; an empty
    /// box is not a draft.
    /// </summary>
    public bool HasDraft => !(CursorInBox && CursorOnFirstRow && CursorColumn == 2);

    /// <summary>The cursor sits in the box right after "❯ " or later: the place typing goes.</summary>
    public bool Editable => CursorInBox && CursorColumn >= 2;

    /// <summary>
    /// After a deletion round that started on a one-row box and that the TUI has read (its input queue empty) and
    /// drawn (the box quiet): the box still has one row and the cursor sits right after "❯ ", so Ctrl+K and Ctrl+U
    /// left nothing on either side of it. What the row shows is not looked at: the colours do not reach the console,
    /// so a placeholder (it changes with the session's state) cannot be told from text. The proof that the box is
    /// empty is the exact "i" and "/clear" checks after typing.
    /// </summary>
    public static bool EmptyAfterRound(PromptBox before, PromptBox after) =>
        before.Height == 1 && after.Height == 1 && after.CursorInBox && after.CursorColumn == 2;

    /// <summary>The same rows as another read of the box (the cursor aside).</summary>
    public bool SameText(PromptBox other) => Rows.SequenceEqual(other.Rows);

    static string Text(string row) => row.StartsWith(Prompt, StringComparison.Ordinal) ? row[Prompt.Length..].Trim() : row.Trim();

    /// <summary>The box holds exactly the typed text on one row, the cursor right after it. The blank after "❯" is
    /// U+00A0 in the box (measured), so the text after the prompt is compared with blanks trimmed.</summary>
    public bool Shows(string text) =>
        Height == 1 && Rows[0].StartsWith(Prompt, StringComparison.Ordinal) && Text(Rows[0]) == text
        && CursorInBox && CursorColumn == 2 + text.Length;
}

/// <summary>What one read of the window shows around the box: the vim input mode and the slash menu's pick.</summary>
internal sealed record ScreenView(PromptBox? Box, string? Mode, string? MenuPick, string Fingerprint, IReadOnlyList<string>? MenuAliases = null)
{
    static readonly Regex ModeLabel = new(@"--\s+([A-Z][A-Z ]*[A-Z])\s+--", RegexOptions.CultureInvariant);
    // the pick's aliases follow it in brackets: "❯ /remote-control (rc)" (measured, Claude Code 2.1.351)
    static readonly Regex MenuRow = new(@"^\s+" + PromptBox.Prompt + @"\s+(/\S+)(?: \(([^)]*)\))?", RegexOptions.CultureInvariant);

    public static ScreenView Parse(IReadOnlyList<string> window, int cursorRow, int cursorColumn)
    {
        var box = PromptBox.Find(window, cursorRow, cursorColumn);
        if (box is null) return new ScreenView(null, null, null, $"no box @{cursorRow},{cursorColumn}");
        PromptBox.Locate(window, out var top, out var bottom);
        string? mode = null, pick = null;
        IReadOnlyList<string>? aliases = null;
        // vim's mode label is drawn under the box (measured: "-- INSERT --"; NORMAL shows none)
        for (int i = bottom + 1; i < window.Count && mode is null; i++)
            if (ModeLabel.Match(window[i]) is { Success: true } m) mode = m.Groups[1].Value;
        // the slash menu is the block of rows right against the box (above it in conhost, below it in a
        // pseudoconsole) and its highlighted entry is an indented "❯ /name" row; rows of the conversation further
        // up are cut off by a blank row (an indented "❯ /x" there is not the menu)
        for (int i = top - 1; i >= 0 && window[i].Trim().Length > 0 && pick is null; i--)
            if (MenuRow.Match(window[i]) is { Success: true } p) (pick, aliases) = Pick(p);
        for (int i = bottom + 1; i < window.Count && window[i].Trim().Length > 0 && pick is null; i++)
            if (MenuRow.Match(window[i]) is { Success: true } p) (pick, aliases) = Pick(p);
        // what decides "drawn": the box, the cursor, the label and the pick; a status line or spinner is left out
        var print = string.Join("\n", box.Rows) + $"\n@{cursorRow},{cursorColumn} {mode} {pick}";
        return new ScreenView(box, mode, pick, print, aliases);
    }

    static (string, IReadOnlyList<string>) Pick(Match m) => (m.Groups[1].Value,
        m.Groups[2].Success ? m.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(a => "/" + a).ToList() : []);
}
