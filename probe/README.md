# ccclear probe

Runs ccclear on throwaway Claude Code sessions the probe starts itself, never on a live one: it
only drives a pid it created (conhost, ConPTY) or the `claude.exe` whose session file carries the fresh
`--session-id` the probe gave its own `wt.exe` call (Windows Terminal).

    dotnet run --project probe -- <mode> <case> <runs> <ccclear.exe> <log>

- `mode`: `conhost` (windowless console), `conpty` (a pseudoconsole the probe makes, no window), `wt` (one Windows
  Terminal window per run, closed after: it opens on the desktop and can take focus, so only when you allow it).
- `case`: `plain`, `draft1`, `draft3` (three lines, cursor moved), `long` (a wrapped line), `vim-insert`,
  `vim-normal` (vim editor mode for that throwaway only, through `--settings`; NORMAL reached with Escape typed into
  the throwaway), `start` (a one-line draft with the cursor moved back to its start), `vim-istart` and `vim-start`
  (the same in vim INSERT and in vim NORMAL mode), `bad-start`, `bad-sid`, `not-claude`, `dead`, and `queue` (a measurement, not a
  ccclear run: how long the console's input queue takes to empty and the box to change after a draft, a deletion round
  and one key; never Enter), and `after-turn` (the one case that sends a prompt, "Reply with the single word ok.",
  so it costs a model call: run it only when you mean to; it waits for the turn to end, saves the window to
  `%TEMP%\ccclear-after-turn-<session id>.txt` and then runs ccclear).
- More cases: `command:<text>` runs ccclear `--command <text>` on the empty box and expects exit 0 (for example
  `"command:/rename probe x"`, `command:/rc`: Remote Control then connects the throwaway to your account until it
  ends); `look:<text>` types the text and logs the window and the session file without Enter; `press:<text>` also
  presses Enter and logs both again 2, 4 and 6 s later (a measurement of what Claude Code does with a command; text
  that is not a command is sent as a prompt and costs a model call). Both always log PASS: they measure, they do not
  judge. `leave-<case>` runs a case with
  `--leave-draft`: a case with a draft passes on exit `3` with the screen as it was, the line not repeating the draft
  and no transcript holding its marker; one with no draft (`leave-plain`, `leave-after-turn`) passes on exit `0`. `leave-queue` is refused (the queue case runs no helper). `leave-vim-start` fails by design: in vim NORMAL mode End
does not move the cursor, so that draft is not seen (the limit the main README states).

The throwaway runs `%USERPROFILE%\.local\bin\claude.exe` (where the native installer puts it) with
`--permission-mode plan` in the current folder (it must be a trusted folder: the probe
never answers the trust prompt: in an untrusted folder every case fails with the trust prompt in the logged window) with every `CLAUDE*` variable removed (inherited, they make it a child session with
no session file). It never sends a prompt, but in the `after-turn` case. A run passes when ccclear's exit code
is the expected one, and for drafts, when no transcript of the project contains the draft's marker (a draft sent
as a prompt would). One line per run goes to the log. A draft is typed and ccclear started only once the box
shows the draft's marker (a live session's draft was drawn long before); a failed run also writes the whole window
to the log.
