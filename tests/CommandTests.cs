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

    [Theory]
    [InlineData("standup")]
    [InlineData("/")]
    [InlineData("/rename x")]
    [InlineData("/Clear")]
    [InlineData("/a1")]
    public void A_command_that_is_not_a_slash_and_lower_case_letters_is_refused(string command) =>
        Assert.Null(Arguments.Parse(["--pid", "4242", "--proc-start", "1000", "--session-id", Sid.ToString(), "--command", command], out _));

    [Fact]
    public void A_repeated_command_is_refused() =>
        Assert.Null(Arguments.Parse(["--pid", "4242", "--command", "/a", "--command", "/b", "--proc-start", "1000"], out _));
}
