using System.Text.RegularExpressions;

namespace Ccclear;

/// <summary>ccclear's arguments (the caller contract): <c>--pid PID --proc-start FILETIME --session-id GUID</c>, and
/// optionally <c>--command /name</c>: another slash command to type instead of <c>/clear</c> (an orchestrator can, for
/// example, wake an idle session with a command of its own, rename it or start Remote Control); and optionally
/// <c>--leave-draft</c>: a draft in the input box is left as it is and nothing is typed (exit 3), instead of deleted.</summary>
internal sealed record Arguments(int Pid, long ProcStart, Guid SessionId, string Command = Arguments.Clear, bool LeaveDraft = false)
{
    public const string Clear = "/clear";
    public const string Rename = "/rename";
    public const string RemoteControl = "/remote-control";
    /// <summary>A typed command must fit the input box's one row, also in a narrow window.</summary>
    public const int MaxCommand = 60;
    const string Expected = "expected --pid PID --proc-start FILETIME --session-id GUID [--command /name] [--leave-draft]";

    // "/name" with a plugin prefix ("/plugin:name") allowed; "/rename <name>", the one command that takes an argument:
    // words of what KeyStroke.Text types, one space between them
    static readonly Regex Shape = new(@"^/[a-z][a-z0-9-]*(?::[a-z0-9][a-z0-9-]*)?(?: [A-Za-z0-9._,:/-]+)*$", RegexOptions.CultureInvariant);

    /// <summary>Commands ccclear never types: they end the session or its login, or open a view or dialog that leaves
    /// no input box (and no proof) behind.</summary>
    public static readonly IReadOnlySet<string> Refused = new HashSet<string>(StringComparer.Ordinal)
    {
        "/exit", "/quit", "/login", "/logout", "/help", "/status", "/config", "/settings", "/model", "/resume",
        "/permissions", "/allowed-tools", "/agents", "/mcp", "/hooks", "/memory", "/doctor", "/context", "/cost",
        "/usage", "/stats", "/export", "/ide", "/plugin", "/plugins", "/theme", "/add-dir", "/terminal-setup",
        "/install-github-app", "/privacy-settings", "/feedback", "/bug", "/rewind", "/output-style", "/upgrade",
    };

    /// <summary>The aliases ccclear types, each with the command it stands for; the slash menu must also list it beside
    /// that pick (measured: "❯ /remote-control (rc)", Claude Code 2.1.351). Other bracketed text there is not
    /// trusted as an alias.</summary>
    public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["/rc"] = RemoteControl,
    };

    /// <summary>The command a typed name runs: the aliased one, or the name itself.</summary>
    public string Runs => Aliases.TryGetValue(Name, out var target) ? target : Name;

    /// <summary>The command's name: what the slash menu matches, without the argument.</summary>
    public string Name => Command.Split(' ', 2)[0];

    /// <summary>The argument after the name (only <c>/rename</c> has one), or null.</summary>
    public string? Argument => Command.Split(' ', 2) is [_, var arg] ? arg : null;

    /// <summary>Null when <paramref name="value"/> is a command ccclear types; else why not.</summary>
    public static string? CommandError(string value)
    {
        if (value.Length > MaxCommand) return $"longer than {MaxCommand} characters";
        if (!Shape.IsMatch(value))
            return "not a slash, lower-case letters, digits and '-' (a plugin's 'plugin:' prefix allowed), then for /rename a name of letters, digits, spaces and . _ , : / -";
        string name = value.Split(' ', 2)[0];
        if (Refused.Contains(name)) return $"{name} is never typed (it ends the session or opens a view or dialog)";
        bool argument = value.Contains(' ');
        if (name == Rename && !argument) return "/rename needs the name to give";
        if (name != Rename && argument) return "only /rename takes an argument";
        return null;
    }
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
                case "--command" when command is null:
                    if (CommandError(value) is { } why) { error = $"bad option --command {value}: {why}"; return null; }
                    command = value; break;
                default: error = $"bad or repeated option {name} {value}"; return null;
            }
        }
        if (pid is null || start is null || sid is null) { error = Expected; return null; }
        return new Arguments(pid.Value, start.Value, sid.Value, command ?? Clear, leaveDraft);
    }
}
