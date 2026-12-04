namespace Ccclear;

/// <summary>ccclear's arguments (the caller contract): <c>--pid PID --proc-start FILETIME --session-id GUID</c>, and
/// optionally <c>--command /name</c>: another slash command without arguments to type instead of <c>/clear</c>
/// (an orchestrator can, for example, wake an idle session with a command of its own); and optionally
/// <c>--leave-draft</c>: a draft in the input box is left as it is and nothing is typed (exit 3), instead of deleted.</summary>
internal sealed record Arguments(int Pid, long ProcStart, Guid SessionId, string Command = Arguments.Clear, bool LeaveDraft = false)
{
    public const string Clear = "/clear";
    const string Expected = "expected --pid PID --proc-start FILETIME --session-id GUID [--command /name] [--leave-draft]";
    const string LeaveDraftFlag = "--leave-draft";

    /// <summary>Parses the options, each at most once, in any order; null with the reason when they are not.</summary>
    public static Arguments? Parse(IReadOnlyList<string> args, out string? error)
    {
        int? pid = null; long? start = null; Guid? sid = null; string? command = null;
        error = null;
        // the flag takes no value: it may stand anywhere between the option pairs, once
        int flags = args.Count(x => x == LeaveDraftFlag);
        if (flags > 1) { error = $"repeated option {LeaveDraftFlag}"; return null; }
        bool leaveDraft = flags == 1;
        if (leaveDraft) args = args.Where(x => x != LeaveDraftFlag).ToList();
        if (args.Count != 6 && args.Count != 8) { error = Expected; return null; }
        for (int i = 0; i < args.Count; i += 2)
        {
            string name = args[i], value = args[i + 1];
            switch (name)
            {
                case "--pid" when pid is null && int.TryParse(value, out var p) && p > 0: pid = p; break;
                case "--proc-start" when start is null && long.TryParse(value, out var t) && t > 0: start = t; break;
                case "--session-id" when sid is null && Guid.TryParse(value, out var g): sid = g; break;
                // only what KeyStroke.Text types: a slash and lower-case letters
                case "--command" when command is null && value.Length > 1 && value[0] == '/' && value.Skip(1).All(c => c is >= 'a' and <= 'z'): command = value; break;
                default: error = $"bad or repeated option {name} {value}"; return null;
            }
        }
        if (pid is null || start is null || sid is null) { error = Expected; return null; }
        return new Arguments(pid.Value, start.Value, sid.Value, command ?? Clear, leaveDraft);
    }
}
