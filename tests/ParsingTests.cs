namespace Ccclear.Tests;

public class ParsingTests
{
    static readonly Guid Sid = Guid.Parse("ee036f38-1bfd-41e1-9118-c497dae0bf0a");

    [Fact]
    public void Arguments_in_any_order()
    {
        var a = Arguments.Parse(["--session-id", Sid.ToString(), "--pid", "65248", "--proc-start", "134399289641140704"], out var e);
        Assert.Null(e);
        Assert.Equal(new Arguments(65248, 134399289641140704, Sid), a);
    }

    [Theory]
    [InlineData("--pid", "1", "--pid", "2", "--session-id", "ee036f38-1bfd-41e1-9118-c497dae0bf0a")]
    [InlineData("--pid", "0", "--proc-start", "5", "--session-id", "ee036f38-1bfd-41e1-9118-c497dae0bf0a")]
    [InlineData("--pid", "1", "--proc-start", "x", "--session-id", "ee036f38-1bfd-41e1-9118-c497dae0bf0a")]
    [InlineData("--pid", "1", "--proc-start", "5", "--session", "ee036f38-1bfd-41e1-9118-c497dae0bf0a")]
    public void Bad_arguments_refused(params string[] args)
    {
        Assert.Null(Arguments.Parse(args, out var e));
        Assert.NotNull(e);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(6)]
    public void Leave_draft_flag_anywhere(int at)
    {
        var args = new List<string> { "--pid", "65248", "--proc-start", "134399289641140704", "--session-id", Sid.ToString() };
        args.Insert(at, "--leave-draft");
        Assert.Equal(new Arguments(65248, 134399289641140704, Sid, Arguments.Clear, LeaveDraft: true), Arguments.Parse(args, out _));
    }

    [Fact]
    public void Leave_draft_flag_twice_refused() => Assert.Null(Arguments.Parse(
        ["--leave-draft", "--pid", "1", "--proc-start", "5", "--session-id", Sid.ToString(), "--leave-draft"], out _));

    [Fact]
    public void Too_few_arguments_refused() => Assert.Null(Arguments.Parse(["--pid", "1"], out _));

    const string Record = """{"pid":65248,"sessionId":"ee036f38-1bfd-41e1-9118-c497dae0bf0a","cwd":"D:\\x","procStart":134399289641140704,"kind":"interactive","entrypoint":"cli","status":"idle"}""";

    [Fact]
    public void Session_record_matches_idle_interactive()
    {
        var r = SessionRecord.Parse(Record);
        Assert.NotNull(r);
        Assert.Null(r!.Mismatch(new Arguments(65248, 134399289641140704, Sid)));
    }

    [Fact]
    public void Session_record_procStart_as_a_string_as_Claude_Code_writes_it() =>
        Assert.Null(SessionRecord.Parse(Record.Replace("134399289641140704", "\"134399289641140704\""))!.Mismatch(new Arguments(65248, 134399289641140704, Sid)));

    [Theory]
    [InlineData(65249, 134399289641140704L, "ee036f38-1bfd-41e1-9118-c497dae0bf0a", "pid")]
    [InlineData(65248, 134399289641140705L, "ee036f38-1bfd-41e1-9118-c497dae0bf0a", "procStart")]
    [InlineData(65248, 134399289641140704L, "00000000-1bfd-41e1-9118-c497dae0bf0a", "sessionId")]
    public void Session_record_mismatch_named(int pid, long start, string sid, string word) =>
        Assert.Contains(word, SessionRecord.Parse(Record)!.Mismatch(new Arguments(pid, start, Guid.Parse(sid))));

    [Theory]
    [InlineData("busy")]
    [InlineData("shell")]
    [InlineData("waiting")]
    public void Session_not_idle_refused(string status) =>
        Assert.Contains("not idle", SessionRecord.Parse(Record.Replace("\"idle\"", $"\"{status}\""))!.Mismatch(new Arguments(65248, 134399289641140704, Sid)));

    [Fact]
    public void Session_not_interactive_refused() =>
        Assert.Contains("not interactive", SessionRecord.Parse(Record.Replace("interactive", "sdk"))!.Mismatch(new Arguments(65248, 134399289641140704, Sid)));

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"pid":1}""")]
    [InlineData("""{"pid":"1","procStart":"5","sessionId":"ee036f38-1bfd-41e1-9118-c497dae0bf0a"}""")]
    public void Unreadable_session_record_is_null(string json) => Assert.Null(SessionRecord.Parse(json));

    [Fact]
    public void Key_text_only_command_characters()
    {
        Assert.Equal(6, KeyStroke.Text("/clear").Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => KeyStroke.Text("/clear\r"));
    }

    [Fact]
    public void Delete_round_has_no_escape_and_no_enter() =>
        Assert.DoesNotContain(KeyStroke.DeleteRound, k => k.VirtualKey is 0x1B or 0x0D || k.Char is '\x1b' or '\r' or '\x03');
}

public class ClaudeImageTests
{
    [Theory]
    [InlineData("claude.exe")]
    [InlineData("CLAUDE.EXE")]
    [InlineData("claude.exe.old.1795470330086.24836")] // the name a Claude Code update leaves on a running session
    public void Session_images_accepted(string name) => Assert.True(ClaudeImage.Is(name));

    [Theory]
    [InlineData("claude.exe.old")]
    [InlineData("claude.exe.old.1795470330086")]
    [InlineData("claude.exe.old.x.1")]
    [InlineData("claude.exe.bak")]
    [InlineData("notclaude.exe")]
    [InlineData("claude.exe.old.1.2.exe")]
    [InlineData("node.exe")]
    public void Other_images_refused(string name) => Assert.False(ClaudeImage.Is(name));
}
