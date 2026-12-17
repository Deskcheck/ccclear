namespace Ccclear;

/// <summary>The exit codes ccclear promises its caller. Exit 4 covers three cases, each named in the line: Enter went
/// and no proof came in 15 s; the Enter write failed after a record went in (Enter may have gone) and no proof came;
/// a failure after the command reached the queue could not finish its deletion rounds (Enter not sent). The last
/// two end "&lt;command&gt; may still be in the box".</summary>
internal static class Exit
{
    public const int Cleared = 0;
    public const int Failed = 1;
    public const int NoMatch = 2;
    /// <summary>--leave-draft and the input box holds a draft: nothing typed, the draft left as it is.</summary>
    public const int DraftLeft = 3;
    public const int TypedNotConfirmed = 4;
}

/// <summary>A console write that failed; <see cref="Written"/> input records reached the queue before it did.</summary>
internal sealed class WriteFailedException(string message, int written) : IOException(message)
{
    public int Written { get; } = written;
}

/// <summary>The target process as the operating system shows it.</summary>
internal interface IProcessProbe
{
    /// <summary>Opens and keeps the process (its pid cannot be reused while held); null and the reason when it is not
    /// claude.exe (or the claude.exe.old.&lt;n&gt;.&lt;n&gt; an update renamed it to) started at <paramref name="procStart"/>, of this user, in this Windows session.</summary>
    IDisposable? Hold(int pid, long procStart, out string? reason);

    /// <summary>One helper per session at a time; null when another one runs on it.</summary>
    IDisposable? Exclusive(int pid, long procStart);

    /// <summary>The text of Claude Code's session file for the pid; null when there is none, "" when it cannot be
    /// read (still locked after retries).</summary>
    string? ReadSessionFile(int pid);
}

/// <summary>The console of the target, once attached.</summary>
internal interface ITargetConsole
{
    bool Attach(int pid, out string? reason);
    IReadOnlyList<int> ProcessList();
    /// <summary>The window's rows top to bottom, and the cursor's row within the window and column.</summary>
    IReadOnlyList<string> ReadWindow(out int cursorRow, out int cursorColumn);
    /// <summary>Input records still waiting in the console's input queue (0: the TUI has read every key); -1 when
    /// the count cannot be read.</summary>
    int PendingInput();
    void Write(IReadOnlyList<KeyStroke> keys);
    void Detach();
}

/// <summary>The helper's steps, in order: check the process, the session file and the screen, delete a draft, type, submit, prove.</summary>
/// <remarks>
/// A screen read alone never proves that the TUI handled the keys: after every write the
/// helper first waits until the console's input queue is empty (the TUI has read every key, measured), then until
/// the box has stayed the same for <see cref="QuietMs"/> (the TUI drew within 0.3 s of reading, measured).
/// </remarks>
internal sealed class ClearFlow(IProcessProbe process, ITargetConsole console, Action<int> sleep, Func<long> nowMs)
{
    const int MaxRounds = 60;
    const int StillRounds = 5;    // rounds in a row that change nothing: the draft will not go
    const int PollMs = 100;
    const int DrainMs = 3_000;    // the TUI reads what it was sent, at most this long
    const int QuietMs = 600;      // the box unchanged this long after the queue drained: drawn (measured <= 0.3 s)
    const int SettleMs = 3_000;   // a box that keeps changing is taken as it is after this long
    const int ShowMs = 3_000;     // typed text shown in the box, at most this long
    const int BeforeEnterMs = 300;
    const int ConfirmMs = 15_000;

    sealed class StopException(string line) : Exception(line);

    bool _clearWritten; // the command went (or may have gone) into the input queue during this run
    string _command = Arguments.Clear; // what this run types: "/clear", or the caller's --command
    string _runs = Arguments.Clear;    // the command it runs: the menu's pick when the typed name is one of its aliases
    SessionRecord? _before;            // the session record right before Enter: /rename's proof compares with it, and
                                       // /remote-control is not typed when it already shows a bridgeSessionId

    public (int Code, string Line) Run(Arguments a)
    {
        _command = a.Command;
        _runs = a.Runs;
        using var held = process.Hold(a.Pid, a.ProcStart, out var why);
        if (held is null) return (Exit.NoMatch, "no match: " + why);
        using var only = process.Exclusive(a.Pid, a.ProcStart);
        if (only is null) return (Exit.NoMatch, $"no match: another ccclear runs on pid {a.Pid}");

        var mismatch = CheckRecord(a, out var first);
        if (mismatch is not null) return (Exit.NoMatch, "no match: " + mismatch);
        // before a draft is deleted: Remote Control already on needs nothing typed (checked again right before Enter)
        if (a.Runs == Arguments.RemoteControl && first?.BridgeSessionId is { } on)
            return (Exit.NoMatch, $"no match: Remote Control is already on (bridgeSessionId {on})");

        if (!console.Attach(a.Pid, out why)) return (Exit.NoMatch, "no match: attach failed: " + why);
        string? enterFailed = null;
        try
        {
            if (!console.ProcessList().Contains(a.Pid))
                return (Exit.NoMatch, $"no match: pid {a.Pid} is not in the attached console's process list");

            var view = Settled();
            if (view.Box is not { Editable: true } box)
                return (Exit.NoMatch, "no match: no input box with the cursor in it on the screen (a dialog, another view, or scrolled back)");
            if (view.Mode is not null && view.Mode != "INSERT")
                return (Exit.NoMatch, $"no match: input mode '{view.Mode}' (only vim INSERT or no vim mode is typed into)");

            // a person's half-typed prompt: the caller asked to leave it, so nothing is typed at all. A draft whose
            // cursor stands at its very start looks like a placeholder: End moves the cursor past a draft's text,
            // leaves it where it is on a placeholder and changes no text, so it is the one key sent before deciding
            // a placeholder is one row: a box of more rows holds a draft (one whose first line is empty, too)
            if (a.LeaveDraft && !box.HasDraft && box.Height == 1)
            {
                try { Send([KeyStroke.End]); }
                catch (Exception e) when (e is StopException or IOException) { return (Exit.Failed, $"failed: {e.Message}; {_command} not typed"); }
                view = Settled();
                if (view.Box is not { Editable: true } ended)
                    return (Exit.NoMatch, "no match: no input box with the cursor in it on the screen after End");
                box = ended;
            }
            if (a.LeaveDraft && (box.HasDraft || box.Height > 1))
                return (Exit.DraftLeft, $"draft left: the input box holds a draft (its text is not repeated here); {_command} not typed");
            // right after the idle check, delete any draft without saving it.
            mismatch = CheckRecord(a);
            if (mismatch is not null) return (Exit.NoMatch, "no match: " + mismatch);
            // the draft's deletion types nothing of the helper's own: a failure there ends the run with no Undo
            try
            {
                if (DeleteUntilEmpty(box, out var reason, out _) is false)
                    return (Exit.Failed, $"failed: {reason}; {_command} not typed");
            }
            catch (Exception e) when (e is StopException or IOException) { return (Exit.Failed, $"failed: {e.Message}; {_command} not typed"); }
            try
            {
                // vim NORMAL mode shows no label, like no vim at all, and there "/" opens the prompt-history search (and
                // "c", "l" are commands; measured). "i" is safe in every mode: NORMAL -> INSERT (the label appears),
                // otherwise it types an "i" that the next rounds delete. Only then is "/clear" typed.
                if (Settled().Mode is null)
                {
                    Send(KeyStroke.Text("i"));
                    if (!WaitFor(v => v.Mode == "INSERT" || v.Box?.Shows("i") == true, out view))
                        return Undo($"failed: after typing 'i' the box shows {Describe(view.Box)}");
                    if (view.Mode != "INSERT" && (view.Box is not { } typed || DeleteUntilEmpty(typed, out _, out _) is false))
                        return Undo("failed: the 'i' typed to leave vim NORMAL mode could not be deleted again");
                }
                // from the first record of "/clear" in the queue on, an Undo that does not finish may leave it in the
                // box: exit 4. A write that put no record in sent nothing; any other failed write may have put some.
                try { console.Write(KeyStroke.Text(_command)); }
                catch (WriteFailedException e) when (e.Written == 0) { throw; }
                catch (IOException) { _clearWritten = true; throw; }
                _clearWritten = true;
                Drain();
                if (!WaitFor(v => v.Box?.Shows(_command) == true, out view))
                    return Undo($"failed: after typing {_command} the box shows {Describe(view.Box)}");

                // the pause keeps Enter out of the typing burst; everything that decides Enter is read after it: the
                // box (text drawn late or typed by a person in the meantime), the slash menu's pick, the session file
                sleep(BeforeEnterMs);
                view = Settled();
                if (view.Box?.Shows(_command) != true)
                    return Undo($"failed: right before Enter the box shows {Describe(view.Box)}");
                // Enter only on the menu's pick of the typed name: the name itself, or for a known alias the command
                // it stands for with the alias listed beside it ("/remote-control (rc)"). No pick at all only for
                // "/rename <name>" (the menu goes once the space is typed, measured); a bare name always shows one
                if (view.MenuPick is null && a.Argument is null)
                    return Undo($"failed: the slash menu shows no pick for {a.Name}");
                if (view.MenuPick is { } pick && pick != a.Name && !(pick == a.Runs && view.MenuAliases?.Contains(a.Name) == true))
                    return Undo($"failed: the slash menu picks {pick}, not {a.Name}");
                _runs = a.Runs;
                mismatch = CheckRecord(a, out _before);
                if (mismatch is not null) return Undo("no match: " + mismatch, Exit.NoMatch);
                if (_runs == Arguments.RemoteControl && _before?.BridgeSessionId is { } bridge)
                    return Undo($"no match: Remote Control is already on (bridgeSessionId {bridge})", Exit.NoMatch);
            }
            catch (StopException stop) { return Undo("failed: " + stop.Message); }
            catch (IOException e) { return Undo("failed: " + e.Message); }

            // Enter alone. A write that put no record in the queue sent nothing: deletion rounds again, as after any
            // other failure (exit 1, or 4 when they do not finish). Any other failed write may still have reached the
            // session: the session file tells.
            try { console.Write([KeyStroke.Enter]); }
            catch (WriteFailedException e) when (e.Written == 0) { return Undo($"failed: writing Enter failed ({e.Message}); Enter not sent"); }
            catch (IOException e) { enterFailed = e.Message; }
        }
        finally { console.Detach(); }

        long until = nowMs() + ConfirmMs;
        while (true)
        {
            var now = SessionRecord.Parse(process.ReadSessionFile(a.Pid) ?? "");
            // /clear is proven by the new sessionId, /rename by the record's new name, /remote-control by its
            // bridgeSessionId (both stay idle: they take no turn, measured); any other command by the session leaving
            // idle (it took the turn)
            if (now is not null && now.Pid == a.Pid && now.ProcStart == a.ProcStart && Proven(a, now) is { } done)
                return (Exit.Cleared, done);
            string proof = _runs switch
            {
                Arguments.Clear => "no new sessionId",
                Arguments.Rename => $"the session's name did not become '{a.Argument}'",
                Arguments.RemoteControl => "no bridgeSessionId in the session file",
                _ => "the session did not leave idle",
            };
            if (nowMs() >= until)
                return (Exit.TypedNotConfirmed, enterFailed is null
                    ? $"typed, not confirmed: {proof} in {ConfirmMs / 1000} s"
                    : $"typed, not confirmed: writing Enter failed ({enterFailed}) and {proof} in {ConfirmMs / 1000} s; {_command} may still be in the box");
            sleep(PollMs * 2);
        }
    }

    /// <summary>Writes keys, then waits until the TUI has read them all (the console's input queue is empty).</summary>
    void Send(IReadOnlyList<KeyStroke> keys)
    {
        console.Write(keys);
        Drain();
    }

    /// <summary>Waits until the TUI has read every key written so far (the console's input queue is empty).</summary>
    void Drain()
    {
        long until = nowMs() + DrainMs;
        while (true)
        {
            int left = console.PendingInput();
            if (left == 0) return;
            if (left < 0) throw new StopException("the console's input queue cannot be read");
            if (nowMs() >= until) throw new StopException($"the session did not read its input in {DrainMs / 1000} s ({left} records left)");
            sleep(PollMs / 4);
        }
    }

    /// <summary>Deletion rounds until two rounds in a row leave an empty box (see <see cref="PromptBox.EmptyAfterRound"/>).
    /// False with the reason when the box goes away, the cursor leaves it, nothing changes for
    /// <see cref="StillRounds"/> rounds, or the rounds run out.</summary>
    bool DeleteUntilEmpty(PromptBox box, out string reason, out PromptBox last)
    {
        int emptyRounds = 0, still = 0;
        last = box;
        for (int round = 1; round <= MaxRounds; round++)
        {
            Send(KeyStroke.DeleteRound);
            var after = Settled().Box;
            if (after is null) { reason = $"the input box went away during deletion round {round}"; return false; }
            last = after;
            if (!after.Editable) { reason = $"the cursor left the input box during deletion round {round}"; return false; }
            emptyRounds = PromptBox.EmptyAfterRound(box, after) ? emptyRounds + 1 : 0;
            still = after.SameText(box) ? still + 1 : 0;
            box = after;
            if (emptyRounds == 2) { reason = ""; return true; }
            if (still == StillRounds && emptyRounds == 0) { reason = $"the input box did not change in {StillRounds} deletion rounds"; return false; }
        }
        reason = $"the input box was not empty after {MaxRounds} deletion rounds";
        return false;
    }

    /// <summary>Leaves the box as empty as the deletion rounds can make it after a typed key went wrong (the input
    /// queue is first in, first out, so these rounds also remove keys the TUI has not drawn yet). The line quotes the
    /// box as the helper last read it, never "empty": an empty box's text is not knowable from the console. Once
    /// "/clear" was written, rounds that do not run to the end (an empty-looking box) may leave it in the box with
    /// Enter not sent: exit 4 "typed, not confirmed", whatever <paramref name="code"/> the failure itself had.</summary>
    (int, string) Undo(string line, int code = Exit.Failed)
    {
        string end; bool done = false;
        try
        {
            var box = Settled().Box;
            if (box is not { Editable: true }) end = $"; the typed text could not be deleted again (the box shows {Describe(box)})";
            else if (DeleteUntilEmpty(box, out var why, out var last)) { done = true; end = $"; deletion rounds sent, the box then showed {Describe(last)}"; }
            else end = $"; the typed text could not be deleted again ({why}; the box shows {Describe(last)})";
        }
        catch (Exception e) when (e is StopException or IOException) { end = $"; the typed text could not be deleted again ({e.Message})"; }
        if (done || !_clearWritten) return (code, line + end);
        var reason = line.StartsWith("failed: ", StringComparison.Ordinal) ? line["failed: ".Length..]
            : line.StartsWith("no match: ", StringComparison.Ordinal) ? line["no match: ".Length..] : line;
        return (Exit.TypedNotConfirmed, "typed, not confirmed: " + reason + end + $"; {_command} may still be in the box");
    }

    bool WaitFor(Func<ScreenView, bool> shown, out ScreenView view)
    {
        long until = nowMs() + ShowMs;
        while (true)
        {
            view = Read();
            if (shown(view)) return true;
            if (nowMs() >= until) return false;
            sleep(PollMs);
        }
    }

    /// <summary>A read once the box, the cursor, the vim label and the menu pick have stayed the same for
    /// <see cref="QuietMs"/> (a status line or spinner elsewhere does not count), or the last read after
    /// <see cref="SettleMs"/>.</summary>
    ScreenView Settled()
    {
        long until = nowMs() + SettleMs;
        var last = Read();
        long since = nowMs();
        while (nowMs() < until)
        {
            sleep(PollMs);
            var next = Read();
            if (next.Fingerprint != last.Fingerprint) { last = next; since = nowMs(); continue; }
            if (nowMs() - since >= QuietMs) return next;
        }
        return last;
    }

    /// <summary>The line of a proven command, or null while the record shows no proof yet.</summary>
    string? Proven(Arguments a, SessionRecord now) => _runs switch
    {
        Arguments.Clear => now.SessionId != a.SessionId ? $"cleared: sessionId {a.SessionId} -> {now.SessionId}" : null,
        // the name alone could be the session's name already: a rename also moves nameSince
        Arguments.Rename => now.Name == a.Argument && now.NameSince != _before?.NameSince ? $"sent: {_command}, the session is named '{now.Name}'" : null,
        Arguments.RemoteControl => now.BridgeSessionId is { } b ? $"sent: {_command}, Remote Control is on (bridgeSessionId {b})" : null,
        _ => now.Status != "idle" ? $"sent: {_command}, the session is '{now.Status}'" : null,
    };

    string? CheckRecord(Arguments a) => CheckRecord(a, out _);

    string? CheckRecord(Arguments a, out SessionRecord? rec)
    {
        rec = null;
        var text = process.ReadSessionFile(a.Pid);
        if (text is null) return $"no session file for pid {a.Pid}";
        rec = SessionRecord.Parse(text);
        return rec is null ? $"session file for pid {a.Pid} unreadable (locked or not a session record)" : rec.Mismatch(a);
    }

    static string Describe(PromptBox? box) => box is null
        ? "no box"
        : $"'{string.Join(" / ", box.Rows.Select(r => r.TrimEnd()))}' (cursor column {box.CursorColumn}{(box.CursorInBox ? "" : ", outside the box")})";

    ScreenView Read()
    {
        var rows = console.ReadWindow(out var row, out var col);
        return ScreenView.Parse(rows, row, col);
    }
}
