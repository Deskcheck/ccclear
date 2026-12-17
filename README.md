# ccclear

Types `/clear` - or another slash command - into a running Claude Code
session on Windows, from outside that session. No window focus, no clipboard, no simulated mouse: `ccclear` attaches
to the session's own console, checks that the session is the one you named and that it is idle, types the command,
and then proves that it worked.

It is a building block for people who run several Claude Code sessions and script them: an orchestrator, a
scheduler, a phone. Some commands, `/clear` first of all, cannot be sent through Remote Control; `ccclear` sends them
on the machine where the session runs.

Works with Claude Code. Not made by or affiliated with Anthropic.

Needs Windows and Claude Code's native install (the session runs as `claude.exe`). A session started through npm
runs as `node.exe` and is refused with exit `2`.

## Download

Take `ccclear.exe` and `ccclear.exe.sha256` from the
[latest release](https://github.com/Deskcheck/ccclear/releases/latest). The exe is one native file (win-x64, no .NET
needed). It is **not code-signed**: check its hash before you run it, or build it from source (below).

```powershell
(Get-FileHash .\ccclear.exe -Algorithm SHA256).Hash.ToLower()   # must equal the first word of ccclear.exe.sha256
```

## Usage

```
ccclear --pid PID --proc-start FILETIME --session-id GUID [--command /name] [--leave-draft]
```

| Argument | Meaning |
|---|---|
| `--pid` | The process id of the session's `claude.exe`. |
| `--proc-start` | That process's start time as a Windows FILETIME (100 ns intervals since 1601-01-01 UTC, what `DateTime.ToFileTimeUtc()` gives), the way Claude Code writes it in its session file. Together with the pid it names one process: a reused pid does not match. |
| `--session-id` | The session's current id. `ccclear` types nothing when the session has moved on to another one. |
| `--command` | Optional. Another slash command to type instead of `/clear`, at most 60 characters: a slash, lower-case letters, digits and `-`, with a plugin's `plugin:` prefix allowed (for example `/compact`, `/remote-control`, `/myplugin:review` or a custom command of your own). Only `/rename` takes an argument, and needs one: the new name, of letters, digits, single spaces and `. _ , : / -` (`/rename build bot 2`). One alias is known, `/rc` for `/remote-control`, and is typed only when the slash menu lists it beside that command. A bare command is submitted only when the slash menu picks exactly it. Never typed (they end the session or its login, or open a view or a dialog that leaves no input box and no proof): `/exit` `/quit` `/login` `/logout` `/help` `/status` `/config` `/settings` `/model` `/resume` `/permissions` `/allowed-tools` `/agents` `/mcp` `/hooks` `/memory` `/doctor` `/context` `/cost` `/usage` `/stats` `/export` `/ide` `/plugin` `/plugins` `/theme` `/add-dir` `/terminal-setup` `/install-github-app` `/privacy-settings` `/feedback` `/bug` `/rewind` `/output-style` `/upgrade`. Another command that opens a view is typed and ends in exit `4` with the view open. |
| `--leave-draft` | Optional, no value. A draft in the input box is left as it is and nothing is typed: exit `3`. Without it the draft is deleted first, as `/clear` does. `ccclear` sees a draft by the cursor, not the text (a placeholder's colour does not reach the console): a placeholder leaves the cursor right after `❯ `, typed text moves it past the text. When the cursor stands right after `❯ `, `ccclear` first sends End, which changes no text and moves the cursor past a draft's text (also in vim INSERT mode), so a draft whose cursor was moved back to its start (Home) is seen too. In vim NORMAL mode End does not move the cursor: a draft whose cursor stands on its first character there is not seen and is deleted. |

Options come in any order, each once. `ccclear` writes exactly one line to stdout and ends with one of these exit
codes:

| Exit | Meaning |
|---|---|
| `0` | Done and proven: `cleared: sessionId <old> -> <new>` for `/clear`, `sent: /rename <name>, the session is named '<name>'`, `sent: /remote-control, Remote Control is on (bridgeSessionId <id>)` (`sent: /rc, ...` when typed so), `sent: /name, the session is '<status>'` for another command. |
| `1` | Failed; nothing was submitted, but a draft in the input box may have been deleted. Also for bad arguments. |
| `2` | No match: the process, the session or the screen is not what was asked for (not idle, a dialog open, another `ccclear` already on it, Remote Control already on for `/remote-control`, ...). Nothing was submitted; a draft in the input box may have been deleted. |
| `3` | Draft left (`--leave-draft` only): the input box holds a draft; nothing was typed and the draft is as it was. |
| `4` | Typed, not confirmed: Enter went but no proof came within 15 s (a new session id, the new name, a `bridgeSessionId`, or a turn), or the command may still be in the input box. |

One case is outside this table: when the session's console closes while `ccclear` is attached, Windows ends
`ccclear` itself, so the exit code is the one Windows gives. The line then says that what was typed is not known.

### Finding the arguments

Claude Code keeps a small JSON file per running session in `~/.claude/sessions/<pid>.json` (or under
`CLAUDE_CONFIG_DIR`) with `pid`, `procStart` and `sessionId`. **This file is Claude Code's own, undocumented format and
may change with any update.** The example below clears every idle interactive session whose working folder is
`C:\src\demo`:

```powershell
$exe = '.\ccclear.exe'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()   # ccclear writes UTF-8 (Windows PowerShell 5.1 reads the OEM code page)
$config = if ($env:CLAUDE_CONFIG_DIR) { $env:CLAUDE_CONFIG_DIR } else { "$HOME\.claude" }
Get-ChildItem "$config\sessions\*.json" | ForEach-Object {
    $s = Get-Content $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($s.kind -eq 'interactive' -and $s.status -eq 'idle' -and $s.cwd -eq 'C:\src\demo') {
        # ccclear has no console window of its own; the pipe makes PowerShell wait for it and read its line
        $line = (& $exe --pid $s.pid --proc-start $s.procStart --session-id $s.sessionId | Out-String).Trim()
        "$($s.pid): exit $LASTEXITCODE, $line"
    }
}
```

`ccclear.exe` is a Windows GUI-subsystem program, so that it never opens or flashes a console window. A caller that
redirects its stdout (a pipe in PowerShell, `RedirectStandardOutput` in .NET, `subprocess` with `stdout=PIPE` in
Python) waits for it and gets its line; a plain `& .\ccclear.exe` in PowerShell does not wait and shows nothing.

## What it checks before it types

1. The pid is `claude.exe` (or the `claude.exe.old.<n>.<n>` an update renames a running exe to), started at
   `--proc-start`, of the same user and Windows session. It holds the process open, so the pid cannot be reused
   during the run.
2. No other `ccclear` runs on that session.
3. The session file has the same pid, start time and session id, and says `interactive` and `idle`. This is
   checked again right before deleting a draft and right before Enter.
4. After attaching to the session's console: the pid is in that console's process list, the input box is on the
   screen with the cursor in it (no dialog, no other view, not scrolled back), and a vim mode label, if one shows, is INSERT. When no label shows (vim NORMAL mode looks the same as vim mode off), it first types `i`: NORMAL mode then turns to INSERT, and otherwise the `i` is just text that it deletes again.
5. A draft in the input box is deleted (it is not saved). Then the command is typed, and Enter is pressed only when
   the box shows exactly the command and the slash menu, if it shows a pick, picks that same command.
6. Proof, from the session file: for `/clear`, a new session id; for `/rename <name>`, that name with a new `nameSince`;
   for `/remote-control`, a `bridgeSessionId` (these two take no turn: the session stays `idle`); for another
   command, the session leaves `idle`. An alias is proven as the command the slash menu picks for it.

After every write of keys before Enter it waits until the session has read its input queue and redrawn the box, so it never judges a
screen the session has not drawn yet. When anything does not match, it removes what it typed and reports.

## Build and test

Needs the .NET 9 SDK on Windows.

```powershell
dotnet test
dotnet publish src -c Release -r win-x64 -o publish   # NativeAOT: also needs the C++ build tools (Visual Studio "Desktop development with C++")
```

The unit tests drive the whole flow against a fake console and real screens read from Claude Code (in
`tests/screens`). The probe in [`probe/`](probe/README.md) runs the exe against throwaway Claude Code sessions it
starts itself; it is not part of CI because it starts `claude.exe`.

## License

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). Made by [Deskcheck](https://deskcheck.pro).
