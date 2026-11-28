# ccclear probe

Runs ccclear on throwaway Claude Code sessions the probe starts itself, never on a live one: it
only drives a pid it created (conhost, ConPTY) or the `claude.exe` whose session file carries the fresh
`--session-id` the probe gave its own `wt.exe` call (Windows Terminal).

    dotnet run --project probe -- <mode> <case> <runs> <helper.exe> <log>

- `mode`: `conhost` (windowless console), `conpty` (a pseudoconsole the probe makes, no window), `wt` (one Windows
  Terminal window per run, closed after: it opens on the desktop and can take focus, so only when you allow it).
- `case`: `plain`, `draft1`, `draft3` (three lines, cursor moved), `long` (a wrapped line), `vim-insert`,
  `vim-normal` (vim editor mode for that throwaway only, through `--settings`; NORMAL reached with Escape typed into
  the throwaway), `bad-start`, `bad-sid`, `not-claude`, `dead`, and `queue` (a measurement, not a
  helper run: how long the console's input queue takes to empty and the box to change after a draft, a deletion round
  and one key; never Enter), and `after-turn` (the one case that sends a prompt, "Reply with the single word ok.",
  so it costs a model call: run it only when you mean to; it waits for the turn to end, saves the window to
  `%TEMP%\ccclear-after-turn-<session id>.txt` and then runs the helper).

The throwaway runs `%USERPROFILE%\.local\bin\claude.exe` (where the native installer puts it) with
`--permission-mode plan` in the current folder (it must be a trusted folder: the probe
never answers the trust prompt) with every `CLAUDE*` variable removed (inherited, they make it a child session with
no session file). It never sends a prompt, but in the `after-turn` case. A run passes when the helper's exit code
is the expected one, and for drafts, when no transcript of the project contains the draft's marker (a draft sent
as a prompt would). One line per run goes to the log. A draft is typed and the helper started only once the box
shows the draft's marker (a live session's draft was drawn long before); a failed run also writes the whole window
to the log.
