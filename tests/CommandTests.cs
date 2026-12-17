namespace Ccclear.Tests;

/// <summary><c>--command /name</c>: the same steps as for <c>/clear</c>, proven by the session leaving idle.</summary>
public class CommandTests
{
    static readonly Guid Sid = Guid.Parse("ee036f38-1bfd-41e1-9118-c497dae0bf0a");
    static readonly Arguments Args = new(4242, 1000, Sid, "/standup");

    readonly FakeTui _tui = new() { Processes = [4242, 777], MenuPickOverride = "/standup" };
    readonly FakeProcess _proc = new();
    long _now;

    (int Code, string Line) Run() => new ClearFlow(_proc, _tui, ms => _now += ms, () => _now).Run(Args);

    [Fact]
    public void The_command_is_typed_and_confirmed_when_the_session_takes_the_turn()
    {
        _tui.OnSubmit = _ => _proc.Status = "busy";
        var (code, line) = Run();
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal("sent: /standup, the session is 'busy'", line);
        Assert.Equal(["/standup"], _tui.Submitted);
    }

    [Fact]
    public void A_session_that_stays_idle_is_typed_not_confirmed()
    {
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Equal("typed, not confirmed: the session did not leave idle in 15 s", line);
    }

    [Fact]
    public void A_new_session_id_alone_does_not_confirm_another_command()
    {
        _tui.OnSubmit = _ => _proc.Sid = Guid.NewGuid();
        Assert.Equal(Exit.TypedNotConfirmed, Run().Code);
    }

    [Fact]
    public void Another_menu_pick_is_not_submitted()
    {
        _tui.MenuPickOverride = "/standup-old";
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("the slash menu picks /standup-old, not /standup", line);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void The_command_option_is_parsed()
    {
        var a = Arguments.Parse(["--pid", "4242", "--command", "/standup", "--proc-start", "1000", "--session-id", Sid.ToString()], out _);
        Assert.Equal(Args, a);
    }

    static Arguments? ParseCommand(string command, out string? error) =>
        Arguments.Parse(["--pid", "4242", "--proc-start", "1000", "--session-id", Sid.ToString(), "--command", command], out error);

    [Theory]
    [InlineData("standup")]
    [InlineData("/")]
    [InlineData("/Clear")]
    [InlineData("/-x")]
    [InlineData("/1x")]
    [InlineData("/a:")]
    [InlineData("/a:b:c")]
    [InlineData("/compact now")]       // only /rename takes an argument
    [InlineData("/rename")]            // and it needs one
    [InlineData("/rename  two spaces")]
    [InlineData("/rename trailing ")]
    [InlineData("/rename Привет")]     // not what KeyStroke.Text types
    [InlineData("/rename a\"b")]
    [InlineData("/rename a|b")]
    [InlineData("/exit")]
    [InlineData("/quit")]
    [InlineData("/logout")]
    [InlineData("/model")]
    [InlineData("/resume")]
    public void A_command_ccclear_does_not_type_is_refused(string command)
    {
        Assert.Null(ParseCommand(command, out var error));
        Assert.StartsWith($"bad option --command {command}: ", error);
    }

    [Fact]
    public void A_command_longer_than_one_row_allows_is_refused()
    {
        var command = "/rename " + new string('x', Arguments.MaxCommand - 7);
        Assert.Null(ParseCommand(command, out var error));
        Assert.Contains($"longer than {Arguments.MaxCommand}", error);
        Assert.NotNull(ParseCommand(command[..^1], out _));
    }

    [Theory]
    [InlineData("/remote-control", "/remote-control", null)]
    [InlineData("/rc", "/rc", null)]
    [InlineData("/myplugin:review", "/myplugin:review", null)]
    [InlineData("/a1", "/a1", null)]
    [InlineData("/rename Build fleet zip push", "/rename", "Build fleet zip push")]
    [InlineData("/rename q744_v0.1.2,x:y/z-w", "/rename", "q744_v0.1.2,x:y/z-w")]
    public void A_command_with_hyphens_digits_a_plugin_prefix_or_a_rename_is_parsed(string command, string name, string? argument)
    {
        var a = ParseCommand(command, out var error);
        Assert.Null(error);
        Assert.Equal(command, a!.Command);
        Assert.Equal(name, a.Name);
        Assert.Equal(argument, a.Argument);
    }

    [Fact]
    public void Every_character_a_parsed_command_may_hold_is_typed()
    {
        const string all = "/rename abcdefghijklmnopqrstuvwxyz ABCDEFGHIJKLMNOPQRSTUVWXYZ 0123456789 ._,:/-";
        Assert.Null(Arguments.CommandError(all[..Arguments.MaxCommand]));
        Assert.Null(Arguments.CommandError("/rename " + all[Arguments.MaxCommand..]));
        Assert.Equal(all.Length, KeyStroke.Text(all).Length);
        Assert.Equal(all, string.Concat(KeyStroke.Text(all).Select(k => k.Char)));
    }

    [Fact]
    public void A_repeated_command_is_refused() =>
        Assert.Null(Arguments.Parse(["--pid", "4242", "--command", "/a", "--command", "/b", "--proc-start", "1000"], out _));

    // ---- /rename and /remote-control take no turn: proven by the session file (measured, Claude Code 2.1.351)

    (int Code, string Line) Run(string command)
    {
        var a = ParseCommand(command, out var error) ?? throw new InvalidOperationException(error);
        return new ClearFlow(_proc, _tui, ms => _now += ms, () => _now).Run(a);
    }

    [Fact]
    public void A_rename_is_typed_whole_and_proven_by_the_new_name()
    {
        _tui.NoMenu = true;
        _tui.OnSubmit = _ => { _proc.Name = "Build fleet zip push"; _proc.NameSince = 200; };
        var (code, line) = Run("/rename Build fleet zip push");
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal("sent: /rename Build fleet zip push, the session is named 'Build fleet zip push'", line);
        Assert.Equal(["/rename Build fleet zip push"], _tui.Submitted);
    }

    [Fact]
    public void A_rename_that_leaves_the_name_is_typed_not_confirmed()
    {
        _tui.NoMenu = true;
        var (code, line) = Run("/rename Build x");
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Equal("typed, not confirmed: the session's name did not become 'Build x' in 15 s", line);
    }

    [Fact]
    public void A_rename_to_the_name_the_session_has_is_proven_only_by_a_new_name_time()
    {
        _tui.NoMenu = true;
        _proc.Name = "Build x";
        Assert.Equal(Exit.TypedNotConfirmed, Run("/rename Build x").Code);
        _tui.OnSubmit = _ => _proc.NameSince = 300;
        Assert.Equal(Exit.Cleared, Run("/rename Build x").Code);
    }

    [Fact]
    public void A_session_that_takes_a_turn_does_not_prove_a_rename()
    {
        _tui.NoMenu = true;
        _tui.OnSubmit = _ => _proc.Status = "busy";
        Assert.Equal(Exit.TypedNotConfirmed, Run("/rename Build x").Code);
    }

    [Fact]
    public void Remote_control_is_proven_by_the_bridge_session_id()
    {
        _tui.MenuPickOverride = "/remote-control";
        _tui.OnSubmit = _ => _proc.Bridge = "session_01abc";
        var (code, line) = Run("/remote-control");
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal("sent: /remote-control, Remote Control is on (bridgeSessionId session_01abc)", line);
    }

    [Fact]
    public void Remote_control_without_a_bridge_session_id_is_typed_not_confirmed()
    {
        _tui.MenuPickOverride = "/remote-control";
        _tui.OnSubmit = _ => _proc.Status = "busy";
        var (code, line) = Run("/remote-control");
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Equal("typed, not confirmed: no bridgeSessionId in the session file in 15 s", line);
    }

    [Fact]
    public void An_alias_the_menu_lists_beside_its_pick_runs_and_is_proven_as_that_command()
    {
        _tui.MenuPickOverride = "/remote-control (rc)";
        _tui.OnSubmit = _ => _proc.Bridge = "session_01abc";
        var (code, line) = Run("/rc");
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal("sent: /rc, Remote Control is on (bridgeSessionId session_01abc)", line);
        Assert.Equal(["/rc"], _tui.Submitted);
    }

    [Fact]
    public void Remote_control_already_on_is_not_typed_again()
    {
        _tui.MenuPickOverride = "/remote-control (rc)";
        _proc.Bridge = "session_01old";
        var (code, line) = Run("/rc");
        Assert.Equal(Exit.NoMatch, code);
        Assert.StartsWith("no match: Remote Control is already on (bridgeSessionId session_01old)", line);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void An_alias_ccclear_does_not_know_is_not_submitted_even_when_the_menu_lists_it()
    {
        _tui.MenuPickOverride = "/exit (q)";
        Assert.Contains("the slash menu picks /exit, not /q", Run("/q").Line);
        _tui.MenuPickOverride = "/review (myplugin)"; // a bracketed tag that is no alias
        var (code, line) = Run("/myplugin");
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("the slash menu picks /review, not /myplugin", line);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void A_known_alias_the_menu_does_not_list_beside_its_command_is_not_submitted()
    {
        _tui.MenuPickOverride = "/remote-control";
        Assert.Contains("the slash menu picks /remote-control, not /rc", Run("/rc").Line);
        _tui.MenuPickOverride = "/rcx (rc)";
        Assert.Contains("the slash menu picks /rcx, not /rc", Run("/rc").Line);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void A_bare_command_the_menu_shows_no_pick_for_is_not_submitted()
    {
        _tui.NoMenu = true;
        var (code, line) = Run("/standup");
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("the slash menu shows no pick for /standup", line);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void Remote_control_already_on_is_refused_before_anything_is_typed_or_deleted()
    {
        _tui.Draft(0, 5, "draft");
        _proc.Bridge = "session_01old";
        var (code, line) = Run("/remote-control");
        Assert.Equal(Exit.NoMatch, code);
        Assert.Equal("no match: Remote Control is already on (bridgeSessionId session_01old)", line);
        Assert.Empty(_tui.Written);
        Assert.Equal(["draft"], _tui.Lines);
    }

    [Fact]
    public void A_name_the_pick_does_not_list_as_an_alias_is_not_submitted()
    {
        _tui.MenuPickOverride = "/remote-control (rc)";
        var (code, line) = Run("/r");
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("the slash menu picks /remote-control, not /r", line);
        Assert.Empty(_tui.Submitted);
    }
}
