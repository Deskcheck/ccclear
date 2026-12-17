namespace Ccclear.Tests;

/// <summary>A model of the Claude Code input box as measured on a real session: Ctrl+K/Ctrl+U per line, Backspace and Delete
/// join lines, a placeholder when empty, the slash menu while the box starts with "/", Enter submits the box text;
/// optionally vim (NORMAL ignores "/" and "c"/"l" start a change, "i" enters INSERT, shown as "-- INSERT --") and a
/// lag (keys drawn only after some reads).</summary>
sealed class FakeTui : ITargetConsole
{
    public List<string> Lines = [""];
    public int Row, Col;
    public bool Attached, AttachFails, Dialog, IgnoreKeys, DropSlash, CursorElsewhere;
    public bool Vim, VimInsert = true;
    public string? ModeLabelOverride, MenuPickOverride;
    public bool NoMenu;               // the box shows text the slash menu does not follow ("/rename x": no menu, measured)
    public int Lag;                 // reads that still show the old screen after a write
    public int DialogAfterWrites = -1;
    public Exception? ThrowOnWrite;
    public int ThrowAtWrite = -1;     // only that write (1-based, counting attempts) throws
    public bool QueueStuck;           // the TUI stops reading its input: the queue never drains
    public bool TickingStatus;        // a status line that changes on every read (a spinner, a clock)
    public Action<int>? OnRead;       // called with the read count, to change the screen between reads
    public string Placeholder = "Try \"how does <filepath> work?\""; // what an empty box shows
    public int[] Processes = [];
    public readonly List<KeyStroke> Written = [];
    public readonly List<string> Submitted = [];
    public readonly List<string> Events = [];
    public int Detaches, Writes, Attempts, Reads;
    public Action<string>? OnSubmit;
    // each write waits for its own Lag reads before the TUI draws it (writes are drawn in order)
    readonly List<(KeyStroke[] Keys, int Reads)> _pending = [];

    public void Draft(int row, int col, params string[] lines) { Lines = [.. lines]; Row = row; Col = col; }

    public bool Attach(int pid, out string? reason) { reason = AttachFails ? "error 5" : null; Attached = !AttachFails; return Attached; }
    public IReadOnlyList<int> ProcessList() => Processes;
    // keys leave the queue as soon as they are written (the TUI reads them); Lag is the drawing after that
    public int PendingInput()
    {
        if (QueueUnreadable) return -1;
        if (QueueStuck) return _pending.Sum(p => p.Keys.Length * 2) + 1;
        if (_pollsLeft > 0) { _pollsLeft--; return 2; }
        return 0;
    }
    public bool QueueUnreadable;      // GetNumberOfConsoleInputEvents fails
    public int DrainAfterPolls;       // the queue empties only after this many polls; keys are drawn only after that
    int _pollsLeft;
    public void Detach() { Flush(); Attached = false; Detaches++; }

    public IReadOnlyList<string> ReadWindow(out int cursorRow, out int cursorColumn)
    {
        Assert.True(Attached, "read while not attached");
        Reads++; // not inside OnRead?.Invoke(...): with no handler the argument is never evaluated
        OnRead?.Invoke(Reads);
        for (int i = 0; i < _pending.Count; i++) _pending[i] = (_pending[i].Keys, _pending[i].Reads + 1);
        while (_pending.Count > 0 && _pending[0].Reads > Lag && _pollsLeft == 0) { foreach (var k in _pending[0].Keys) Apply(k); _pending.RemoveAt(0); }
        var w = new List<string> { " Claude Code v2.1.332", "" };
        if (Dialog) { w.Add(" Do you want to proceed?"); w.Add(" ❯ 1. Yes"); cursorRow = 3; cursorColumn = 0; return w; }
        bool empty = Lines.Count == 1 && Lines[0].Length == 0;
        string? pick = NoMenu ? null : MenuPickOverride ?? (Lines.Count == 1 && Lines[0].StartsWith('/') ? "/clear" : null);
        if (pick is not null) w.Add($"  ❯ {pick}                                        Start a new session with empty context");
        w.Add(new string('─', 120));
        int top = w.Count;
        for (int i = 0; i < Lines.Count; i++)
            w.Add((i == 0 ? "❯ " /* measured on 2.1.332: the box puts U+00A0 after the prompt */ : "  ") + (empty ? Placeholder : Lines[i]));
        w.Add(new string('─', 120));
        var label = ModeLabelOverride ?? (Vim && VimInsert ? "INSERT" : null);
        w.Add((label is null ? "" : $"  -- {label} -- ") + "  ⏵⏵ bypass permissions on (shift+tab to cycle)" + (TickingStatus ? $" · {Reads}" : ""));
        cursorRow = CursorElsewhere ? 0 : top + Row; cursorColumn = CursorElsewhere ? 0 : 2 + Col;
        return w;
    }

    public void Write(IReadOnlyList<KeyStroke> keys)
    {
        Assert.True(Attached, "write while not attached");
        Attempts++;
        if (ThrowOnWrite is not null && (ThrowAtWrite < 0 || ThrowAtWrite == Attempts))
        {
            // a partial write: the records that went in reach the queue (two per key) before the failure
            if (ThrowOnWrite is WriteFailedException { Written: > 0 } w) _pending.Add((keys.Take(w.Written / 2).ToArray(), 0));
            throw ThrowOnWrite;
        }
        Writes++;
        _pollsLeft = DrainAfterPolls;
        Events.Add("write " + string.Concat(keys.Select(k => k.VirtualKey == 0x0D ? "<Enter>" : k.Char >= ' ' ? k.Char.ToString() : $"<{k.VirtualKey:X2}>")));
        Written.AddRange(keys);
        if (DialogAfterWrites >= 0 && Writes > DialogAfterWrites) Dialog = true;
        _pending.Add((keys.ToArray(), 0));
    }

    void Flush()
    {
        foreach (var (keys, _) in _pending) foreach (var k in keys) Apply(k);
        _pending.Clear();
    }

    void Apply(KeyStroke k)
    {
        if (IgnoreKeys) return;
        var line = Lines[Row];
        switch (k)
        {
            case { Ctrl: true, VirtualKey: 0x4B }: Lines[Row] = line[..Col]; return;
            case { Ctrl: true, VirtualKey: 0x55 }: Lines[Row] = line[Col..]; Col = 0; return;
            case { VirtualKey: 0x08 }:
                if (Col > 0) { Lines[Row] = line.Remove(Col - 1, 1); Col--; }
                else if (Row > 0) { Col = Lines[Row - 1].Length; Lines[Row - 1] += line; Lines.RemoveAt(Row); Row--; }
                return;
            case { VirtualKey: 0x2E }:
                if (Col < line.Length) Lines[Row] = line.Remove(Col, 1);
                else if (Row < Lines.Count - 1) { Lines[Row] += Lines[Row + 1]; Lines.RemoveAt(Row + 1); }
                return;
            case { VirtualKey: 0x23 }: Col = line.Length; return; // End
            case { VirtualKey: 0x0D }:
                var text = string.Join("\n", Lines);
                Submitted.Add(text); OnSubmit?.Invoke(text); Lines = [""]; Row = Col = 0; return;
        }
        if (Vim && !VimInsert)
        {
            if (k.Char == 'i') VimInsert = true;
            return; // NORMAL: "/" and the rest do nothing in this model
        }
        if (DropSlash && k.Char == '/') return;
        Lines[Row] = line.Insert(Col, k.Char.ToString()); Col++;
    }
}

sealed class FakeProcess : IProcessProbe, IDisposable
{
    public string? HoldFails;
    public bool OtherHelper, Missing, Unreadable;
    public string Status = "idle";
    public Guid Sid = Guid.Parse("ee036f38-1bfd-41e1-9118-c497dae0bf0a");
    public int Holds, Releases, Reads;
    public Func<int, string>? StatusOnRead;
    public string Name = "project-af";
    public long NameSince = 100;
    public string? Bridge;

    public IDisposable? Hold(int pid, long procStart, out string? reason)
    {
        reason = HoldFails; if (HoldFails is not null) return null;
        Holds++; return this;
    }

    public IDisposable? Exclusive(int pid, long procStart) => OtherHelper ? null : new Lock(this);

    sealed class Lock(FakeProcess p) : IDisposable { public void Dispose() => p.Releases++; }

    public string? ReadSessionFile(int pid)
    {
        Reads++;
        if (Missing) return null;
        if (Unreadable) return "";
        var status = StatusOnRead?.Invoke(Reads) ?? Status;
        var bridge = Bridge is null ? "" : $$""","bridgeSessionId":"{{Bridge}}" """.TrimEnd();
        return $$"""{"pid":{{pid}},"procStart":"1000","sessionId":"{{Sid}}","kind":"interactive","status":"{{status}}","name":"{{Name}}","nameSince":{{NameSince}}{{bridge}}}""";
    }

    public void Dispose() => Releases++;
}

public class ClearFlowTests
{
    static readonly Arguments Args = new(4242, 1000, Guid.Parse("ee036f38-1bfd-41e1-9118-c497dae0bf0a"));

    readonly FakeTui _tui = new() { Processes = [4242, 777] };
    readonly FakeProcess _proc = new();
    readonly List<string> _sleeps = [];
    long _now;

    public ClearFlowTests() => _tui.OnSubmit = text => { if (text == "/clear") _proc.Sid = Guid.NewGuid(); };

    (int Code, string Line) Run() => Run(Args);
    (int Code, string Line) Run(Arguments a) => new ClearFlow(_proc, _tui, ms => { _now += ms; _tui.Events.Add("sleep " + ms); }, () => _now).Run(a);

    [Fact]
    public void Leave_draft_types_nothing_into_a_draft()
    {
        _tui.Draft(0, 9, "qdraftxyz");
        var (code, line) = Run(Args with { LeaveDraft = true });
        Assert.Equal(Exit.DraftLeft, code);
        Assert.StartsWith("draft left:", line);
        Assert.DoesNotContain("qdraftxyz", line); // the draft's text is a person's, not the caller's
        Assert.Equal(0, _tui.Writes);
        Assert.Equal(["qdraftxyz"], _tui.Lines);
    }

    [Fact]
    public void Leave_draft_sees_a_box_of_more_rows_without_a_key()
    {
        _tui.Draft(0, 0, "", "second line"); // the first line empty, the cursor on it: only the rows tell
        var (code, _) = Run(Args with { LeaveDraft = true });
        Assert.Equal(Exit.DraftLeft, code);
        Assert.Equal(["", "second line"], _tui.Lines);
        Assert.Equal(0, _tui.Writes);
    }

    [Theory]
    [InlineData("qdraftxyz")]
    [InlineData("a")]
    public void Leave_draft_sees_a_draft_whose_cursor_is_at_its_start(params string[] draft)
    {
        _tui.Draft(0, 0, draft);
        var (code, line) = Run(Args with { LeaveDraft = true });
        Assert.Equal(Exit.DraftLeft, code);
        Assert.StartsWith("draft left:", line);
        Assert.Equal(draft, _tui.Lines); // End moved the cursor and changed no text
        Assert.Equal([KeyStroke.End], _tui.Written);
        Assert.Empty(_tui.Submitted);
    }

    [Fact]
    public void Leave_draft_still_clears_an_empty_box()
    {
        var (code, line) = Run(Args with { LeaveDraft = true });
        Assert.Equal(Exit.Cleared, code);
        Assert.StartsWith("cleared:", line);
    }

    bool BoxEmpty => _tui.Lines is [""];

    [Fact]
    public void Empty_box_cleared_and_confirmed()
    {
        var (code, line) = Run();
        Assert.Equal(Exit.Cleared, code);
        Assert.StartsWith("cleared: sessionId ee036f38", line);
        Assert.Equal(["/clear"], _tui.Submitted);
        Assert.Single(_tui.Written, k => k.VirtualKey == 0x0D);
        Assert.Equal(1, _tui.Detaches);
        Assert.Equal(2, _proc.Releases); // the process handle and the one-helper lock
    }

    [Fact]
    public void Enter_is_its_own_write_after_the_pause()
    {
        Run();
        int enter = _tui.Events.IndexOf("write <Enter>"), clear = _tui.Events.IndexOf("write /clear"), pause = _tui.Events.IndexOf("sleep 300");
        Assert.True(clear >= 0 && clear < pause && pause < enter, string.Join(" | ", _tui.Events));
        // nothing is written between the pause and Enter: the reads after the pause decide it
        Assert.DoesNotContain(_tui.Events[(pause + 1)..enter], e => e.StartsWith("write"));
    }

    [Fact]
    public void Text_landing_during_the_pause_is_not_submitted()
    {
        // a late draw (or a person's paste) right after the box showed exactly "/clear"
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300" && _tui.Lines is ["/clear"]) { _tui.Lines = ["/clear", "pasted line"]; _tui.Row = 1; _tui.Col = 11; } };
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("right before Enter the box shows", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty, string.Join("|", _tui.Lines) + " :: " + line);
    }

    [Fact]
    public void Busy_during_the_pause_no_enter()
    {
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") _proc.Status = "busy"; };
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("not idle", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty);
    }

    [Fact]
    public void Write_failing_mid_typing_deletes_what_was_typed()
    {
        // writes: round, round (the empty box), "i", round, round (the "i" deleted), "/clear" = 6; "/cl" goes in
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 6 of 12", 6);
        _tui.ThrowAtWrite = 6;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("wrote 6 of 12", line);
        Assert.Matches("deletion rounds sent, the box then showed '❯.Try \"how does", line); // the blank after ❯ is U+00A0
        Assert.Contains(_tui.Events, e => e == "write <4B><55><08><2E>" && _tui.Events.IndexOf(e) > 4);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty, string.Join("|", _tui.Lines));
    }

    [Fact]
    public void Enter_write_that_sent_nothing_deletes_clear_again()
    {
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 2", 0);
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") _tui.ThrowAtWrite = _tui.Attempts + 1; };
        _tui.ThrowAtWrite = 0;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("Enter not sent", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty, string.Join("|", _tui.Lines));
    }

    [Fact]
    public void Enter_write_that_sent_nothing_and_an_undo_that_cannot_write_is_code_4()
    {
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 2", 0);
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") _tui.ThrowAtWrite = -1; }; // every write from Enter on
        _tui.ThrowAtWrite = 0;
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.StartsWith("typed, not confirmed: writing Enter failed", line);
        Assert.EndsWith("/clear may still be in the box", line);
        Assert.Empty(_tui.Submitted);
        Assert.Equal(["/clear"], _tui.Lines);
    }

    [Theory]
    [InlineData(false)] // the slash menu picks another command
    [InlineData(true)]  // the session went busy (a refusal, 2, without the leftover)
    public void Any_undo_that_cannot_finish_after_clear_was_written_is_code_4(bool busy)
    {
        if (busy) _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") { _proc.Status = "busy"; _tui.ThrowAtWrite = -1; } };
        else
        {
            _tui.MenuPickOverride = "/compact";
            _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") _tui.ThrowAtWrite = -1; };
        }
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 8", 0);
        _tui.ThrowAtWrite = 0;
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.StartsWith("typed, not confirmed: ", line);
        Assert.Contains(busy ? "not idle" : "the slash menu picks /compact", line);
        Assert.EndsWith("/clear may still be in the box", line);
        Assert.Empty(_tui.Submitted);
        Assert.Equal(["/clear"], _tui.Lines);
    }

    [Fact]
    public void Clear_write_that_sent_nothing_and_an_undo_that_cannot_write_stays_code_1()
    {
        // writes: round, round, "i", round, round, then "/clear" (write 6) puts no record in, nor does any write after
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 12", 0);
        _tui.ThrowAtWrite = 0;
        _tui.OnRead = _ => { if (_tui.Events.Count(e => e.StartsWith("write")) == 5) _tui.ThrowAtWrite = -1; };
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("wrote 0 of 12", line);
        Assert.DoesNotContain("/clear may still be in the box", line);
        Assert.DoesNotContain(_tui.Written, k => k.Char == '/');
    }

    [Fact]
    public void Clear_write_that_put_some_records_and_an_undo_that_cannot_write_is_code_4()
    {
        // "/clear" (write 6) puts "/" in (2 of 12 records) and fails; every write after it fails
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 2 of 12", 2);
        _tui.ThrowAtWrite = 0;
        _tui.OnRead = _ => { if (_tui.Events.Count(e => e.StartsWith("write")) == 5) _tui.ThrowAtWrite = -1; };
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Contains("wrote 2 of 12", line);
        Assert.EndsWith("/clear may still be in the box", line);
    }

    [Fact]
    public void Clear_not_shown_and_an_undo_that_cannot_write_is_code_4()
    {
        // "/clear" goes into the queue but the box never shows it (the TUI drops "/"), and every write after it fails
        _tui.DropSlash = true;
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 8", 0);
        _tui.ThrowAtWrite = 0;
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "write /clear") _tui.ThrowAtWrite = -1; };
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Contains("after typing /clear the box shows", line);
        Assert.EndsWith("/clear may still be in the box", line);
    }

    [Fact]
    public void Undo_that_cannot_finish_before_clear_was_written_stays_code_1()
    {
        // every write after the "i" fails: its deletion fails, and so does the Undo; "/clear" was never written
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 0 of 8", 0);
        _tui.ThrowAtWrite = 0;
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "write i") _tui.ThrowAtWrite = -1; };
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.StartsWith("failed: ", line);
        Assert.DoesNotContain("/clear may still be in the box", line);
        Assert.DoesNotContain(_tui.Written, k => k.Char == '/');
    }

    [Fact]
    public void Enter_write_failing_after_a_record_is_told_by_the_session_file()
    {
        _tui.ThrowOnWrite = new WriteFailedException("WriteConsoleInput wrote 1 of 2", 1);
        _tui.OnRead = _ => { if (_tui.Events.LastOrDefault() == "sleep 300") _tui.ThrowAtWrite = _tui.Attempts + 1; };
        _tui.ThrowAtWrite = 0;
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Contains("writing Enter failed", line);
        Assert.Equal(1, _tui.Detaches);
    }

    [Fact]
    public void Failure_in_the_drafts_deletion_types_nothing_more()
    {
        _tui.Draft(0, 5, "a draft");
        _tui.QueueStuck = true;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("did not read its input", line);
        Assert.EndsWith("/clear not typed", line);
        Assert.DoesNotContain("typed text", line);
        Assert.Equal(1, _tui.Writes);
    }

    [Fact]
    public void Queue_that_drains_late_is_waited_for()
    {
        _tui.DrainAfterPolls = 5; // keys sit in the queue (and are not drawn) for five polls after each write
        _tui.Draft(2, 10, "line one", "line two", "line three");
        var (code, line) = Run();
        Assert.True(code == Exit.Cleared, line);
        Assert.Equal(["/clear"], _tui.Submitted);
    }

    [Fact]
    public void Unreadable_queue_stops_the_typing()
    {
        _tui.QueueUnreadable = true;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("input queue cannot be read", line);
        Assert.DoesNotContain(_tui.Written, k => k.Char == '/' || k.VirtualKey == 0x0D);
    }

    [Fact]
    public void Cursor_leaving_the_box_stops_the_rounds()
    {
        _tui.Draft(0, 5, "a draft");
        _tui.OnRead = _ => { if (_tui.Writes >= 1) { _tui.CursorElsewhere = true; _tui.IgnoreKeys = true; } };
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("cursor left the input box during deletion round 1", line);
        Assert.Equal(1, _tui.Writes);
    }

    [Fact]
    public void Queue_that_does_not_drain_stops_the_typing()
    {
        _tui.QueueStuck = true;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("did not read its input", line);
        Assert.DoesNotContain(_tui.Written, k => k.Char == '/' || k.VirtualKey == 0x0D);
    }

    [Theory]
    [InlineData("Ask a follow-up or press tab to accept: run the tests")]
    [InlineData("")]
    public void Empty_box_with_any_placeholder_is_cleared(string placeholder)
    {
        // the box's colours do not reach the console: an empty box's text is not knowable, so it is never the proof
        _tui.Placeholder = placeholder;
        var (code, line) = Run();
        Assert.True(code == Exit.Cleared, line);
        Assert.Equal(["/clear"], _tui.Submitted);
    }

    [Fact]
    public void Ticking_status_line_does_not_hold_the_settle()
    {
        _tui.TickingStatus = true;
        Assert.Equal(Exit.Cleared, Run().Code);
        // the whole run, confirmation included, without each settle running out at 3 s (5 settles: 15 s)
        Assert.True(_now < 8_000, $"{_now} ms");
    }

    [Theory]
    [InlineData(2, 10, "line one", "line two", "line three")]
    [InlineData(1, 3, "line one", "line two", "line three")]
    [InlineData(0, 0, "a draft with the cursor at its start")]
    [InlineData(0, 4, "Try \"how does <filepath> work?\"")]
    public void Draft_deleted_and_never_submitted(int row, int col, params string[] draft)
    {
        _tui.Draft(row, col, draft);
        var (code, _) = Run();
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal(["/clear"], _tui.Submitted);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Slow_repaint_still_clears(int lag)
    {
        _tui.Lag = lag;
        _tui.Draft(0, 0, "draft at cursor start");
        var (code, line) = Run();
        Assert.True(code == Exit.Cleared, line + " || " + string.Join(" | ", _tui.Events));
        Assert.Equal(["/clear"], _tui.Submitted);
    }

    [Fact]
    public void Stalled_tui_leaves_no_clear_behind()
    {
        _tui.Lag = 1_000; // never draws while the helper runs; everything applies at detach
        _tui.Draft(0, 0, "draft at cursor start");
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        // a one-row box with the cursor at its start reads as empty; the exact "i" check stops the run, and the line
        // quotes the box as it was read (never "empty")
        Assert.Matches("after typing 'i' the box shows '❯.draft at cursor start'", line); // U+00A0 after ❯
        Assert.Matches("the box then showed '❯.draft at cursor start'", line);
        Assert.DoesNotContain("box is empty", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty, string.Join("|", _tui.Lines) + " :: " + line);
    }

    [Fact]
    public void Busy_just_before_enter_no_enter_and_clear_removed()
    {
        _tui.Draft(2, 10, "line one", "line two", "line three");
        _proc.StatusOnRead = n => n >= 3 ? "busy" : "idle";
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("not idle", line);
        Assert.DoesNotContain(_tui.Written, k => k.VirtualKey == 0x0D);
        Assert.True(BoxEmpty);
    }

    [Fact]
    public void Process_not_held_nothing_attached()
    {
        _proc.HoldFails = "pid 4242 started at 5, not 1000 (another process)";
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("another process", line);
        Assert.Equal(0, _tui.Detaches);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Another_helper_on_the_session_nothing_attached()
    {
        _proc.OtherHelper = true;
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("another ccclear", line);
        Assert.Equal(0, _tui.Detaches);
    }

    [Fact]
    public void Busy_session_nothing_written()
    {
        _proc.Status = "busy";
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("not idle", line);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Missing_session_file_no_match()
    {
        _proc.Missing = true;
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("no session file", line);
    }

    [Fact]
    public void Unreadable_session_file_is_named_so()
    {
        _proc.Unreadable = true;
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("unreadable", line);
    }

    [Fact]
    public void Session_busy_at_the_second_check_nothing_written()
    {
        _proc.StatusOnRead = n => n >= 2 ? "busy" : "idle";
        var (code, _) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Empty(_tui.Written);
        Assert.Equal(1, _tui.Detaches);
    }

    [Fact]
    public void Attach_fails_no_match()
    {
        _tui.AttachFails = true;
        Assert.Equal(Exit.NoMatch, Run().Code);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Pid_not_in_console_list_nothing_written()
    {
        _tui.Processes = [777];
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("process list", line);
        Assert.Empty(_tui.Written);
        Assert.Equal(1, _tui.Detaches);
    }

    [Fact]
    public void Dialog_on_screen_nothing_written()
    {
        _tui.Dialog = true;
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("no input box", line);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Cursor_outside_the_box_nothing_written()
    {
        _tui.CursorElsewhere = true;
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("cursor", line);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Box_gone_during_deletion_no_clear()
    {
        _tui.DialogAfterWrites = 1;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("went away", line);
        Assert.DoesNotContain(_tui.Written, k => k.VirtualKey == 0x0D || k.Char == '/');
    }

    [Fact]
    public void Write_that_throws_still_detaches_and_releases()
    {
        _tui.ThrowOnWrite = new IOException("WriteConsoleInput wrote 0 of 8");
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Equal("failed: WriteConsoleInput wrote 0 of 8; /clear not typed", line);
        Assert.Equal(1, _tui.Detaches);
        Assert.Equal(2, _proc.Releases);
    }

    [Fact]
    public void Draft_that_will_not_go_is_not_submitted()
    {
        _tui.Draft(1, 3, "line one", "line two");
        _tui.IgnoreKeys = true;
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("did not change in 5 deletion rounds", line);
        Assert.Equal(5 * 4, _tui.Written.Count); // stops early, not 60 rounds of keys
        Assert.DoesNotContain(_tui.Written, k => k.VirtualKey == 0x0D || k.Char == '/');
    }

    [Fact]
    public void Slash_not_shown_and_no_vim_box_left_empty()
    {
        _tui.DropSlash = true; // "/" eaten, and "i" then types an "i" (no vim): the helper must clean up
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("deletion rounds sent", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty);
    }

    [Fact]
    public void Vim_insert_mode_cleared()
    {
        _tui.Vim = true; _tui.VimInsert = true;
        _tui.Draft(0, 5, "hello vim");
        Assert.Equal(Exit.Cleared, Run().Code);
        Assert.Equal(["/clear"], _tui.Submitted);
    }

    [Fact]
    public void Vim_normal_mode_enters_insert_then_clears()
    {
        _tui.Vim = true; _tui.VimInsert = false;
        _tui.Draft(0, 5, "hello vim");
        var (code, _) = Run();
        Assert.Equal(Exit.Cleared, code);
        Assert.Equal(["/clear"], _tui.Submitted);
        int i = _tui.Written.FindIndex(k => k.Char == 'i'), slash = _tui.Written.FindIndex(k => k.Char == '/');
        Assert.InRange(i, 0, slash - 1); // "/" in NORMAL opens the prompt-history search: never before "i"
        Assert.DoesNotContain(_tui.Written, k => k.VirtualKey == 0x1B);
    }

    [Fact]
    public void Other_vim_mode_nothing_written()
    {
        _tui.ModeLabelOverride = "VISUAL";
        var (code, line) = Run();
        Assert.Equal(Exit.NoMatch, code);
        Assert.Contains("VISUAL", line);
        Assert.Empty(_tui.Written);
    }

    [Fact]
    public void Menu_picking_another_command_no_enter()
    {
        _tui.MenuPickOverride = "/clear-x";
        var (code, line) = Run();
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("/clear-x", line);
        Assert.Empty(_tui.Submitted);
        Assert.True(BoxEmpty);
    }

    [Fact]
    public void No_new_session_id_is_code_4_after_15_s()
    {
        _tui.OnSubmit = null;
        var (code, line) = Run();
        Assert.Equal(Exit.TypedNotConfirmed, code);
        Assert.Contains("15 s", line);
    }
}
