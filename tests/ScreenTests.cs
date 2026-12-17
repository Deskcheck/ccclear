using System.Runtime.InteropServices;

namespace Ccclear.Tests;

/// <summary>Real windows read from throwaway sessions (Claude Code 2.1.332, tests/screens; the banner's folder replaced by C:\project),
/// and wt-named-empty.txt from a live renamed session (Windows Terminal; its conversation and status rows replaced by neutral text).</summary>
public class ScreenTests
{
    static ScreenView Load(string name, (int Row, string Text)? replace = null)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "screens", name));
        var cursor = lines[0]["# cursor ".Length..].Split(',');
        var window = lines[1..];
        if (replace is { } r) window[r.Row] = r.Text;
        return ScreenView.Parse(window, int.Parse(cursor[0]), int.Parse(cursor[1]));
    }

    [Fact]
    public void Conhost_typed_clear_menu_above_the_box()
    {
        var v = Load("conhost-clear-typed.txt");
        Assert.NotNull(v.Box);
        Assert.True(v.Box!.Shows("/clear"));
        Assert.Equal("/clear", v.MenuPick);
        Assert.Null(v.Mode);
    }

    [Fact]
    public void Conpty_typed_clear_menu_below_the_box()
    {
        var v = Load("conpty-clear-typed.txt");
        Assert.True(v.Box?.Shows("/clear"));
        Assert.Equal("/clear", v.MenuPick);
    }

    [Fact]
    public void Conhost_empty_box_is_editable_and_shows_no_menu()
    {
        var v = Load("conhost-empty.txt");
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
        Assert.Null(v.MenuPick);
    }

    [Theory]
    [InlineData("conhost-empty.txt", false)]                     // placeholder 'Try "..."', cursor right after "❯ "
    [InlineData("conhost-empty-other-placeholder.txt", false)]   // the follow-up placeholder
    [InlineData("conhost-after-turn-empty.txt", false)]          // a bare "❯"
    [InlineData("conhost-vim-insert-draft.txt", true)]           // "hello vim", cursor after it
    [InlineData("conhost-clear-typed.txt", true)]                // "/clear" typed (a draft to a person)
    public void Draft_is_told_by_the_cursor(string screen, bool draft) => Assert.Equal(draft, Load(screen).Box!.HasDraft);

    [Fact]
    public void Vim_insert_label_is_read()
    {
        var v = Load("conhost-vim-insert-draft.txt");
        Assert.Equal("INSERT", v.Mode);
        Assert.False(v.Box!.Shows("/clear"));
    }

    [Fact]
    public void Indented_slash_row_in_the_conversation_is_not_the_menu()
    {
        // row 3 of the window: the banner's folder row, with blank rows between it and the menu
        Assert.Equal("/clear", Load("conhost-clear-typed.txt", (3, "  ❯ /compact    (an indented row in a reply)")).MenuPick);
    }

    [Fact]
    public void No_menu_against_the_box_gives_no_pick()
    {
        Assert.Null(Load("conhost-empty.txt", (3, "  ❯ /compact    (an indented row in a reply)")).MenuPick);
    }

    [Fact]
    public void Empty_box_after_a_turn_counts_as_empty()
    {
        // captured after one real turn in a throwaway session (it costs a model call): the box shows no placeholder
        var v = Load("conhost-after-turn-empty.txt");
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
        Assert.True(PromptBox.EmptyAfterRound(v.Box!, v.Box!));
        Assert.Null(v.Mode);
        Assert.Null(v.MenuPick); // the conversation's "❯ Reply with …" row starts at column 0: not a menu
    }

    [Fact]
    public void Empty_box_with_another_placeholder_counts_as_empty()
    {
        // conhost-empty.txt with its placeholder text replaced (not captured: a session after a turn shows other
        // grey text, and the helper must not depend on it)
        var v = Load("conhost-empty-other-placeholder.txt");
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
        Assert.True(PromptBox.EmptyAfterRound(v.Box!, v.Box!));
        Assert.False(v.Box!.Shows("/clear"));
        Assert.Null(v.MenuPick);
    }

    [Fact]
    public void Native_struct_sizes_match_windows()
    {
        Assert.Equal(20, Marshal.SizeOf<WindowsTargetConsole.InputRecord>());
        Assert.Equal(22, Marshal.SizeOf<WindowsTargetConsole.BufferInfo>());
    }

    // A renamed session draws its name inside the box's top rule (measured on a 209-column Windows
    // Terminal: 187 x '─', " демо - разбор логов ", '─'). The window here is conhost-empty.txt with its top rule named.
    // earlierBox: a full-width rule and a "❯" row above the box (an older box left in the scrollback), so a wrong pick
    // of rules finds a box there instead of none
    static ScreenView Named(Func<int, string> topRule, Func<int, string>? bottomRule = null, bool earlierBox = false)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "screens", "conhost-empty.txt"));
        var cursor = lines[0]["# cursor ".Length..].Split(',');
        var window = lines[1..].ToList();
        var rules = Enumerable.Range(0, window.Count).Where(i => window[i].Length >= 20 && window[i].All(c => c == '─')).ToArray();
        int top = rules[^2], bottom = rules[^1], width = window[top].Length, row = int.Parse(cursor[0]);
        window[top] = topRule(width);
        if (bottomRule is not null) window[bottom] = bottomRule(width);
        if (earlierBox) { window.InsertRange(top, [new string('─', width), "❯ earlier prompt"]); row += 2; }
        return ScreenView.Parse(window, row, int.Parse(cursor[1]));
    }

    static string NamedRule(int width, string name) => new string('─', width - name.Length - 3) + " " + name + " ─";

    [Theory]
    [InlineData("демо - разбор логов")]
    [InlineData("demo nightly build")]
    [InlineData("x")]
    public void Named_session_box_is_found_and_editable(string name)
    {
        var v = Named(w => NamedRule(w, name));
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Named_rule_shorter_than_the_window_is_not_a_rule(bool earlierBox)
    {
        var box = Named(w => NamedRule(w - 10, "demo nightly build"), earlierBox: earlierBox).Box;
        if (earlierBox) Assert.False(box is { Height: 1, Editable: true }); // the short row is not the top rule
        else Assert.Null(box);
    }

    [Fact]
    public void Named_rule_with_two_names_is_not_a_rule() =>
        Assert.Null(Named(w => new string('─', w - 12) + " a ─── b ──").Box);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Named_bottom_rule_is_not_a_box(bool earlierBox)
    {
        var box = Named(w => new string('─', w), w => NamedRule(w, "demo nightly build"), earlierBox).Box;
        if (earlierBox) Assert.False(box is { Height: 1, Editable: true });
        else Assert.Null(box);
    }

    // A named row under the box is not the box's top rule: the bottom rule is the last plain one.
    [Fact]
    public void Named_row_below_the_box_does_not_hide_it()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "screens", "conhost-empty.txt"));
        var cursor = lines[0]["# cursor ".Length..].Split(',');
        var window = lines[1..].ToList();
        int width = window.Max(r => r.Length);
        window.Add(NamedRule(width, "tasks"));
        var v = ScreenView.Parse(window, int.Parse(cursor[0]), int.Parse(cursor[1]));
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
    }

    // A long name in a narrow window leaves few '─' before it.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    public void Named_rule_with_few_dashes_before_the_name_is_found(int dashes)
    {
        var v = Named(w => new string('─', dashes) + " " + new string('n', w - dashes - 3) + " ─");
        Assert.True(v.Box is { Height: 1, Editable: true });
    }

    // A wide character takes two cells; read back as one char the row is shorter than the window
    // (not measured on a live console; read back as two chars the row has the window's length and passes anyway).
    [Theory]
    [InlineData("会话", 2)]
    [InlineData("세션 이름", 4)]
    public void Named_rule_with_wide_characters_is_found(string name, int wideCells)
    {
        var v = Named(w => new string('─', w - name.Length - wideCells - 3) + " " + name + " ─");
        Assert.True(v.Box is { Height: 1, Editable: true });
    }

    // The edge of a named rule, one cell short of the window is a rule, two cells short is not; a name of
    // plain and of wide characters (each read back as one char).
    [Theory]
    [InlineData("demo nightly build", 1, true)]
    [InlineData("demo nightly build", 2, false)]
    [InlineData("会话", 1, true)]
    [InlineData("会话", 2, false)]
    public void Named_rule_edge_is_one_cell_short(string name, int shortBy, bool found)
    {
        int wide = name.Count(c => c >= '\u4E00' && c <= '\u9FFF');
        var box = Named(w => new string('─', w - shortBy - name.Length - wide - 3) + " " + name + " ─").Box;
        if (found) Assert.True(box is { Height: 1, Editable: true });
        else Assert.Null(box);
    }

    // A named rule with wide characters that is short in cells too is not a rule.
    [Fact]
    public void Named_rule_with_wide_characters_short_in_cells_is_not_a_rule() =>
        Assert.Null(Named(w => new string('─', w - 2 - 2 - 3 - 3) + " 会话 ─").Box);

    // A real screen of a renamed idle session (Windows Terminal, 209 columns, read from the
    // session's own console): " demo review " inside the top rule.
    [Fact]
    public void Real_named_session_screen_shows_an_empty_editable_box()
    {
        var v = Load("wt-named-empty.txt");
        Assert.True(v.Box is { Height: 1, Editable: true, CursorColumn: 2 });
        Assert.Null(v.MenuPick);
    }

    // A named top rule with /clear typed and the slash menu under the box (a pseudoconsole draws it below).
    [Fact]
    public void Named_box_with_clear_typed_shows_the_menu_pick()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "screens", "conpty-clear-typed.txt"));
        var cursor = lines[0]["# cursor ".Length..].Split(',');
        var window = lines[1..];
        var rules = Enumerable.Range(0, window.Length).Where(i => window[i].Length >= 20 && window[i].All(c => c == '─')).ToArray();
        int top = rules[^2], width = window[top].Length;
        window[top] = NamedRule(width, "demo nightly build");
        var plain = Load("conpty-clear-typed.txt");
        var v = ScreenView.Parse(window, int.Parse(cursor[0]), int.Parse(cursor[1]));
        Assert.NotNull(v.Box);
        Assert.True(v.Box!.Shows("/clear"));
        Assert.Equal(plain.MenuPick, v.MenuPick);
        Assert.NotNull(v.MenuPick);
    }

    [Theory]
    [InlineData("  ❯ /remote-control (rc)                            Control this session from your phone", "/remote-control", "/rc")]
    [InlineData("  ❯ /clear (reset, new)                              Clear conversation history", "/clear", "/reset,/new")]
    [InlineData("  ❯ /deep-research                                  [dynamic workflow] Deep research (fan-out)", "/deep-research", "")]
    public void The_menu_pick_carries_the_aliases_listed_beside_it(string row, string pick, string aliases)
    {
        var rule = new string('─', 120);
        var view = ScreenView.Parse([" Claude Code", "", row, rule, "❯ /x", rule], 4, 4);
        Assert.Equal(pick, view.MenuPick);
        Assert.Equal(aliases, string.Join(",", view.MenuAliases ?? []));
    }
}
