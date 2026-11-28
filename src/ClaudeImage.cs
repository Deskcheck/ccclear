using System.Text.RegularExpressions;

namespace Ccclear;

/// <summary>
/// The image names a Claude Code session's process runs under: <c>claude.exe</c>, or the
/// <c>claude.exe.old.&lt;n&gt;.&lt;n&gt;</c> a Claude Code update renames a running exe to (seen on a
/// session started before the update). Its pid, start time and session file stay, so it is still the session.
/// </summary>
internal static partial class ClaudeImage
{
    public static bool Is(string fileName) => Name().IsMatch(fileName);

    [GeneratedRegex(@"^claude\.exe(\.old\.[0-9]+\.[0-9]+)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
