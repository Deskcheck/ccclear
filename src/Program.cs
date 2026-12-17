using System.Diagnostics;
using Ccclear;

// ccclear --pid PID --proc-start FILETIME --session-id GUID [--command /name] [--leave-draft]
// Types /clear into that Claude Code session's console (or, with --command, another slash command). One line on stdout;
// exit 0 done (/clear: a new sessionId seen; /rename: the new name; /remote-control: a bridgeSessionId; another command:
// the session left idle) · 2 no match, nothing submitted
// (a draft may have been deleted) · 3 draft left (--leave-draft: the box holds a draft, nothing typed) · 4 typed, not confirmed (no proof in 15 s, or the command may be left in the box;
// see Exit) · 1 failed, nothing submitted, a draft may have been deleted (also for bad arguments: a caller's mistake
// is not "another session").
// Bound to the caller's stdout before the console is swapped; UTF-8 so the box's "❯" survives.
var stdout = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
var written = 0;
void Say(string line)
{
    if (Interlocked.Exchange(ref written, 1) != 0) return; // one line, also when the console closes under the run
    stdout.WriteLine(line);
    stdout.Flush();
}
WindowsTargetConsole.Closing = () => Say("failed: the session's console closed while ccclear was attached; what was typed is not known");
try
{
    var a = Arguments.Parse(args, out var error);
    if (a is null) { Say("failed: bad arguments: " + error); return Exit.Failed; }
    var clock = Stopwatch.StartNew();
    var (code, line) = new ClearFlow(new WindowsProcessProbe(), new WindowsTargetConsole(), Thread.Sleep, () => clock.ElapsedMilliseconds).Run(a);
    Say(line);
    return code;
}
catch (Exception e)
{
    Say("failed: " + e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" "));
    return Exit.Failed;
}
