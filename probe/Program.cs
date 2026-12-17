// The probe: runs ccclear on throwaway Claude Code sessions it starts itself. See README.md.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

static class Probe
{
    static readonly string Claude = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    static StreamWriter Log = null!;

    static int Main(string[] a)
    {
        if (a.Length != 5) { Console.Error.WriteLine("probe <conhost|conpty|wt> <case> <runs> <helper.exe> <log>"); return 64; }
        string mode = a[0], kase = a[1], helper = Path.GetFullPath(a[3]);
        int runs = int.Parse(a[2]), pass = 0;
        Log = new StreamWriter(a[4], true, new UTF8Encoding(false)) { AutoFlush = true };
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(n => n.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)).ToList())
            Environment.SetEnvironmentVariable(name, null);
        FreeConsole(); // never type into the console this probe was started from
        for (int i = 1; i <= runs; i++)
        {
            string verdict;
            try { verdict = Once(mode, kase, helper); }
            catch (Exception e) { verdict = "FAIL exception " + e.Message.ReplaceLineEndings(" "); }
            if (verdict.StartsWith("PASS")) pass++;
            L($"{mode} {kase} run {i}/{runs}: {verdict}");
        }
        L($"{mode} {kase}: {pass}/{runs} passed");
        return pass == runs ? 0 : 1;
    }

    static void L(string s) => Log.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}");

    static string Once(string mode, string kase, string helper)
    {
        // leave-<case>: the same case run with --leave-draft; a draft is then left as it is (exit 3)
        bool leave = kase.StartsWith("leave-");
        if (leave) kase = kase["leave-".Length..];
        if (leave && kase == "queue") return "FAIL leave-queue: the queue case runs no helper, so the flag would not be tried";
        if (leave && kase.Contains(':')) return $"FAIL leave-{kase}: the command, look and press cases do not take the flag";
        var sid = Guid.NewGuid();
        bool vim = kase.StartsWith("vim-");
        using var t = Throwaway.Start(mode, sid, vim ? VimSettings() : null);
        var rec = WaitRecord(t.Pid, sid, 60_000);
        if (rec is null)
        {
            string f = Path.Combine(Home, "sessions", t.Pid + ".json");
            string text = File.Exists(f) ? File.ReadAllText(f) : "(no session file)";
            string win; try { win = Window(t.Pid); } catch (Exception e) { win = "(window: " + e.Message + ")"; }
            return "FAIL throwaway session file not idle in 60 s; file: " + text + "\n  window:\n    " + string.Join("\n    ", win.TrimEnd().Split(Environment.NewLine));
        }
        Thread.Sleep(2500); // the TUI draws its box after the record turns idle
        var ps = rec.Value.GetProperty("procStart"); long start = ps.ValueKind == JsonValueKind.String ? long.Parse(ps.GetString()!) : ps.GetInt64();
        string marker = "qdraft" + string.Concat(Guid.NewGuid().ToString("N").Take(8).Select(c => (char)('a' + c % 26)));
        if (kase == "queue") return Queue(t.Pid, string.Concat(Enumerable.Repeat("word ", 80)) + marker);
        if (kase == "after-turn")
        {
            // the one case that sends a prompt (a model call): the empty box after a turn
            var turn = AfterTurn(t.Pid, sid);
            if (turn is not null) return turn;
        }

        // look:<text> types the text and reads the window, Enter never; press:<text> then presses Enter and reads
        // the window and the session file again (a measurement of what Claude Code does with a typed command)
        if (kase.StartsWith("look:") || kase.StartsWith("press:")) return Look(t.Pid, kase);
        // command:<text> runs ccclear --command <text> on the empty box and expects exit 0
        if (kase.StartsWith("command:"))
        {
            var (c, l) = RunHelper(helper, t.Pid, start, sid, false, kase["command:".Length..]);
            string f = Path.Combine(Home, "sessions", t.Pid + ".json");
            return c == 0 ? $"PASS 0: {l}" : $"FAIL expected 0, got {c}: {l}\n  session file: {File.ReadAllText(f)}\n  window after the helper:\n    "
                + string.Join("\n    ", Window(t.Pid).TrimEnd().Split(Environment.NewLine));
        }

        string draft = kase switch
        {
            "draft1" => "one line " + marker,
            "draft3" or "bad-start" or "bad-sid" or "vim-normal" => $"line one {marker}|line two|line three",
            "vim-insert" or "start" or "vim-start" or "vim-istart" => "one line " + marker,
            "long" => string.Concat(Enumerable.Repeat("word ", 80)) + marker,
            _ => "",
        };
        string drawn = "";
        if (draft != "")
        {
            TypeDraft(t.Pid, draft, kase switch { "draft3" => 12, "start" or "vim-start" or "vim-istart" => draft.Length, _ => 0 }, escapeAfter: kase is "vim-normal" or "vim-start");
            // a live session's draft was drawn long before the helper runs: start it only once the box shows the
            // marker (a 400-character draft typed in one burst took over 2 s to draw under load, measured)
            long ms = WaitDrawn(t.Pid, marker, 15_000);
            if (ms < 0) return $"FAIL the probe's draft was not drawn in 15 s; the box shows {Screen(t.Pid)}";
            drawn = $" (draft drawn in {ms} ms)";
        }

        int pid = t.Pid; Guid argSid = sid;
        switch (kase)
        {
            case "bad-start": start += 1; break;
            case "bad-sid": argSid = Guid.NewGuid(); break;
            case "not-claude": pid = Environment.ProcessId; start = Process.GetCurrentProcess().StartTime.ToFileTimeUtc(); break;
            case "dead": t.Kill(); break;
        }
        var screenBefore = kase is "bad-start" or "bad-sid" || (leave && draft != "") ? Screen(t.Pid) : null;

        var (code, line) = RunHelper(helper, pid, start, argSid, leave);
        bool refusal = kase is "bad-start" or "bad-sid" or "not-claude" or "dead";
        if (refusal)
        {
            if (code != 2) return $"FAIL expected 2, got {code}: {line}";
            if (screenBefore is not null && Screen(t.Pid) != screenBefore) return $"FAIL refused but the screen changed: {line}";
            return $"PASS 2: {line}";
        }
        if (leave && draft != "")
        {
            if (code != 3) return $"FAIL expected 3, got {code}: {line}{drawn}\n  window after the helper:\n    "
                + string.Join("\n    ", Window(t.Pid).TrimEnd().Split(Environment.NewLine));
            Thread.Sleep(1_000); // anything typed would be drawn by now
            if (Screen(t.Pid) != screenBefore) return $"FAIL draft left but the screen changed: {line}; the box shows {Screen(t.Pid)}";
            if (line.Contains(marker)) return $"FAIL the line repeats the draft: {line}";
            if (TranscriptsMention(marker)) return $"FAIL the draft marker {marker} reached a transcript: {line}";
            return $"PASS 3: {line}{drawn}";
        }
        if (code != 0) return $"FAIL expected 0, got {code}: {line}{drawn}\n  window after the helper:\n    "
            + string.Join("\n    ", Window(t.Pid).TrimEnd().Split(Environment.NewLine));
        if (draft != "" && TranscriptsMention(marker)) return $"FAIL the draft marker {marker} reached a transcript: {line}";
        return $"PASS 0: {line}{drawn}";
    }

    static string Look(int pid, string kase)
    {
        bool press = kase.StartsWith("press:");
        string text = kase[(kase.IndexOf(':') + 1)..];
        string file = Path.Combine(Home, "sessions", pid + ".json");
        string before = File.ReadAllText(file);
        TypeDraft(pid, text, 0);
        Thread.Sleep(1500);
        var sb = new StringBuilder($"PASS look {text}\n  session file before: {before}\n  window after typing:\n    "
            + string.Join("\n    ", Window(pid).TrimEnd().Split(Environment.NewLine)));
        if (press)
        {
            Attached(pid, (cin, cout) => { var r = new List<Rec>(); Key(r, '\r', 0x0D, 0); WriteConsoleInputW(cin, r.ToArray(), (uint)r.Count, out _); return 0; });
            for (int i = 1; i <= 3; i++)
            {
                Thread.Sleep(2000);
                sb.Append($"\n  {i * 2} s after Enter, session file: {File.ReadAllText(file)}");
            }
            sb.Append("\n  window 6 s after Enter:\n    " + string.Join("\n    ", Window(pid).TrimEnd().Split(Environment.NewLine)));
        }
        return sb.ToString();
    }

    static (int, string) RunHelper(string helper, int pid, long start, Guid sid, bool leaveDraft, string? command = null)
    {
        var psi = new ProcessStartInfo(helper) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = new UTF8Encoding(false) };
        foreach (var x in new[] { "--pid", pid.ToString(), "--proc-start", start.ToString(), "--session-id", sid.ToString() }) psi.ArgumentList.Add(x);
        if (leaveDraft) psi.ArgumentList.Add("--leave-draft");
        if (command is not null) { psi.ArgumentList.Add("--command"); psi.ArgumentList.Add(command); }
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(true); return (-1, "helper hung (no exit in 60 s)"); }
        return (p.ExitCode, output.Result.Trim());
    }

    static JsonElement? WaitRecord(int pid, Guid sid, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            try
            {
                var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(Home, "sessions", pid + ".json"))).RootElement;
                if (e.GetProperty("sessionId").GetString() == sid.ToString() && e.GetProperty("status").GetString() == "idle") return e;
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException) { }
            Thread.Sleep(300);
        }
        return null;
    }

    static bool TranscriptsMention(string marker)
    {
        var since = DateTime.Now.AddMinutes(-5);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Home, "projects"), "*.jsonl", SearchOption.AllDirectories))
        {
            if (File.GetLastWriteTime(f) < since) continue;
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (new StreamReader(s).ReadToEnd().Contains(marker)) return true;
            }
            catch (IOException) { }
        }
        return false;
    }

    // ---- typing a draft and reading the screen of a throwaway (attach, act, detach)

    // vim editor mode for one throwaway only (--settings), never in the user's own settings
    static string VimSettings()
    {
        var f = Path.Combine(Path.GetTempPath(), "ccclear-probe-vim-settings.json");
        File.WriteAllText(f, "{\"editorMode\":\"vim\"}");
        return f;
    }

    static void TypeDraft(int pid, string draft, int leftMoves, bool escapeAfter = false)
    {
        Attached(pid, (cin, cout) =>
        {
            var recs = new List<Rec>();
            var lines = draft.Split('|');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) Key(recs, '\n', 0x0D, 0x0010); // Shift+Enter: a new line in the box
                foreach (var c in lines[i]) Key(recs, c, (ushort)(VkKeyScanW(c) & 0xff), 0);
            }
            for (int i = 0; i < leftMoves; i++) Key(recs, '\0', 0x25, 0);
            if (escapeAfter) Key(recs, '\x1b', 0x1B, 0); // vim NORMAL, in the probe's own throwaway only
            WriteConsoleInputW(cin, recs.ToArray(), (uint)recs.Count, out _);
            return 0;
        });
        Thread.Sleep(300);
    }

    /// <summary>Milliseconds until the box shows the marker (rows joined, blanks and wrap marks dropped); -1 when it
    /// does not within <paramref name="ms"/>.</summary>
    static long WaitDrawn(int pid, string marker, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var box = string.Concat(Screen(pid).Where(c => !char.IsWhiteSpace(c) && c != '/'));
            if (box.Contains(marker, StringComparison.Ordinal)) return sw.ElapsedMilliseconds;
            Thread.Sleep(100);
        }
        return -1;
    }

    /// <summary>Measures, for three writes (a long draft, one deletion round, "i"), how long the console input queue
    /// takes to drain (the TUI has read every key) and how long until the box changes. Never presses Enter.</summary>
    static string Queue(int pid, string draft)
    {
        string BoxOf(nint cout)
        {
            GetConsoleScreenBufferInfo(cout, out var info);
            var rows = new List<string>();
            for (int y = info.WindowTop; y <= info.WindowBottom; y++)
            {
                var buf = new StringBuilder(info.SizeX + 1);
                ReadConsoleOutputCharacterW(cout, buf, (uint)info.SizeX, (uint)(ushort)y << 16, out var n);
                rows.Add(buf.ToString(0, (int)Math.Min(n, (uint)buf.Length)).TrimEnd());
            }
            // The probe runs only fresh sessions it starts itself, with no name, so it looks for plain rules only; the helper's
            // PromptBox also takes a top rule that carries a session's name.
            var r = Enumerable.Range(0, rows.Count).Where(i => rows[i].Length >= 20 && rows[i].All(ch => ch == '─')).ToList();
            return r.Count < 2 ? "(no box)" : string.Join(" / ", rows[(r[^2] + 1)..r[^1]]) + $" @{info.CursorX},{info.CursorY}";
        }
        string Step(nint cin, nint cout, string name, List<Rec> recs)
        {
            var before = BoxOf(cout);
            var sw = Stopwatch.StartNew();
            WriteConsoleInputW(cin, recs.ToArray(), (uint)recs.Count, out _);
            long drained = -1, changed = -1; uint peak = 0;
            while (sw.ElapsedMilliseconds < 5_000 && (drained < 0 || changed < 0))
            {
                if (GetNumberOfConsoleInputEvents(cin, out var n)) { peak = Math.Max(peak, n); if (n == 0 && drained < 0) drained = sw.ElapsedMilliseconds; }
                if (changed < 0 && BoxOf(cout) != before) changed = sw.ElapsedMilliseconds;
                Thread.Sleep(2);
            }
            return $"{name}: {recs.Count} records, queue peak {peak}, drained {drained} ms, box changed {changed} ms";
        }
        return Attached(pid, (cin, cout) =>
        {
            var d = new List<Rec>(); foreach (var c in draft) Key(d, c, (ushort)(VkKeyScanW(c) & 0xff), 0);
            var del = new List<Rec>(); Key(del, '\x0B', 0x4B, 0x0008); Key(del, '\x15', 0x55, 0x0008); Key(del, '\b', 0x08, 0); Key(del, '\0', 0x2E, 0);
            var i = new List<Rec>(); Key(i, 'i', 0x49, 0);
            var a = Step(cin, cout, "draft", d); Thread.Sleep(1_000);
            var b = Step(cin, cout, "round", del); Thread.Sleep(500);
            var c2 = Step(cin, cout, "i", i); Thread.Sleep(300);
            Step(cin, cout, "cleanup", del);
            return $"PASS info {a}; {b}; {c2}";
        });
    }

    /// <summary>Sends one short prompt, waits for the turn to end (the session file busy, then idle again), and writes
    /// the window with its cursor to %TEMP%\ccclear-after-turn-&lt;sid&gt;.txt (the tests/screens format). Null when
    /// the session is idle again; else the FAIL line.</summary>
    static string? AfterTurn(int pid, Guid sid)
    {
        Attached(pid, (cin, cout) =>
        {
            var recs = new List<Rec>();
            foreach (var c in "Reply with the single word ok.") Key(recs, c, (ushort)(VkKeyScanW(c) & 0xff), 0);
            WriteConsoleInputW(cin, recs.ToArray(), (uint)recs.Count, out _);
            Thread.Sleep(300);
            var enter = new List<Rec>(); Key(enter, '\r', 0x0D, 0);
            WriteConsoleInputW(cin, enter.ToArray(), (uint)enter.Count, out _);
            return 0;
        });
        var sw = Stopwatch.StartNew();
        bool busy = false;
        while (sw.ElapsedMilliseconds < 30_000 && !busy)
        {
            try { busy = JsonDocument.Parse(File.ReadAllText(Path.Combine(Home, "sessions", pid + ".json"))).RootElement.GetProperty("status").GetString() != "idle"; }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException) { }
            Thread.Sleep(100);
        }
        if (!busy) return "FAIL the prompt did not make the session busy in 30 s";
        if (WaitRecord(pid, sid, 180_000) is null) return "FAIL the turn did not end in 180 s";
        Thread.Sleep(2500);
        var file = Path.Combine(Path.GetTempPath(), $"ccclear-after-turn-{sid}.txt");
        Attached(pid, (_, cout) =>
        {
            GetConsoleScreenBufferInfo(cout, out var info);
            var sb = new StringBuilder($"# cursor {info.CursorY - info.WindowTop},{info.CursorX}\n");
            for (int y = info.WindowTop; y <= info.WindowBottom; y++)
            {
                var buf = new StringBuilder(info.SizeX + 1);
                ReadConsoleOutputCharacterW(cout, buf, (uint)info.SizeX, (uint)(ushort)y << 16, out var n);
                sb.Append(buf.ToString(0, (int)Math.Min(n, (uint)buf.Length)).TrimEnd()).Append('\n');
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            return 0;
        });
        L($"after-turn window saved: {file}");
        return null;
    }

    static string Screen(int pid)
    {
        // only the input box (rows between the last two full-width rules): hints around it change on their own;
        // plain rules only, like the copy above (the probe's sessions have no name)
        var rows = Window(pid).Split(Environment.NewLine);
        var rules = Enumerable.Range(0, rows.Length).Where(i => rows[i].Length >= 20 && rows[i].All(ch => ch == '─')).ToList();
        return rules.Count < 2 ? "(no box)" : string.Join(" / ", rows[(rules[^2] + 1)..rules[^1]]);
    }

    /// <summary>The whole window, for the log of a failed run.</summary>
    static string Window(int pid) => Attached(pid, (_, cout) =>
    {
        GetConsoleScreenBufferInfo(cout, out var info);
        var sb = new StringBuilder();
        for (int y = info.WindowTop; y <= info.WindowBottom; y++)
        {
            var buf = new StringBuilder(info.SizeX + 1);
            ReadConsoleOutputCharacterW(cout, buf, (uint)info.SizeX, (uint)(ushort)y << 16, out var n);
            sb.AppendLine(buf.ToString(0, (int)Math.Min(n, (uint)buf.Length)).TrimEnd());
        }
        return sb.ToString();
    });

    static T Attached<T>(int pid, Func<nint, nint, T> act)
    {
        FreeConsole();
        if (!AttachConsole((uint)pid)) throw new InvalidOperationException($"probe cannot attach to {pid}: {Marshal.GetLastWin32Error()}");
        SetConsoleCtrlHandler(0, true);
        var cin = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0);
        var cout = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
        try { return act(cin, cout); }
        finally { CloseHandle(cin); CloseHandle(cout); FreeConsole(); }
    }

    static void Key(List<Rec> r, char c, ushort vk, uint ctrl)
    {
        r.Add(new Rec { Type = 1, Down = 1, Repeat = 1, Vk = vk, Char = c, Ctrl = ctrl });
        r.Add(new Rec { Type = 1, Down = 0, Repeat = 1, Vk = vk, Char = c, Ctrl = ctrl });
    }

    // ---- throwaway sessions

    sealed class Throwaway : IDisposable
    {
        public int Pid;
        nint _pc, _wtWindow;
        Thread? _drain;
        string? _wtTitle;

        public static Throwaway Start(string mode, Guid sid, string? settings)
        {
            string args = $"--permission-mode plan --session-id {sid}" + (settings is null ? "" : $" --settings {settings}");
            var t = new Throwaway();
            switch (mode)
            {
                case "conhost": t.StartConhost(args); break;
                case "conpty": t.StartConPty(args); break;
                case "wt": t.StartWt(args, sid); break;
                default: throw new ArgumentException("mode " + mode);
            }
            return t;
        }

        void StartConhost(string args)
        {
            FreeConsole();
            Marshal.ThrowExceptionForHR(AllocConsoleWithOptions(new AllocOptions { Mode = 2 /* no window */ }, out _));
            var hin = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0);
            var hout = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
            if (hin == -1 || hout == -1) throw new InvalidOperationException("the probe's windowless console has no CONIN$/CONOUT$");
            SetHandleInformation(hin, 1, 1); SetHandleInformation(hout, 1, 1);
            var si = new StartupInfoEx(); si.Info.cb = Marshal.SizeOf<StartupInfoEx>();
            si.Info.dwFlags = 0x100; si.Info.hStdInput = hin; si.Info.hStdOutput = hout; si.Info.hStdError = hout;
            Create(args, true, 0, ref si);
            CloseHandle(hin); CloseHandle(hout);
            FreeConsole(); // the console lives on in the throwaway
        }

        void StartConPty(string args)
        {
            CreatePipe(out var inR, out var inW, 0, 0);
            CreatePipe(out var outR, out var outW, 0, 0);
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(120 | (40 << 16), inR, outW, 0, out _pc));
            CloseHandle(inR); CloseHandle(outW);
            var output = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(outR, true), FileAccess.Read);
            _drain = new Thread(() => { var b = new byte[8192]; try { while (output.Read(b) > 0) { } } catch (IOException) { } }) { IsBackground = true };
            _drain.Start();
            var si = new StartupInfoEx(); si.Info.cb = Marshal.SizeOf<StartupInfoEx>(); si.Info.dwFlags = 0x100;
            nint size = 0; InitializeProcThreadAttributeList(0, 1, 0, ref size);
            si.AttributeList = Marshal.AllocHGlobal(size); InitializeProcThreadAttributeList(si.AttributeList, 1, 0, ref size);
            UpdateProcThreadAttribute(si.AttributeList, 0, 0x00020016, _pc, IntPtr.Size, 0, 0);
            try { Create(args, false, 0x00080000, ref si); }
            finally { DeleteProcThreadAttributeList(si.AttributeList); Marshal.FreeHGlobal(si.AttributeList); }
        }

        void StartWt(string args, Guid sid)
        {
            _wtTitle = "ccclear-throwaway-" + sid.ToString("N")[..8];
            var psi = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
            foreach (var x in new[] { "-w", "new", "new-tab", "--title", _wtTitle, "--suppressApplicationTitle", "-d", Environment.CurrentDirectory, Claude })
                psi.ArgumentList.Add(x);
            foreach (var x in args.Split(' ')) psi.ArgumentList.Add(x);
            Process.Start(psi)!.WaitForExit(15_000);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 60_000 && Pid == 0)
            {
                foreach (var f in Directory.EnumerateFiles(Path.Combine(Home, "sessions"), "*.json"))
                {
                    try { var e = JsonDocument.Parse(File.ReadAllText(f)).RootElement; if (e.GetProperty("sessionId").GetString() == sid.ToString()) Pid = e.GetProperty("pid").GetInt32(); }
                    catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException) { }
                }
                Thread.Sleep(300);
            }
            _wtWindow = FindWindowW("CASCADIA_HOSTING_WINDOW_CLASS", _wtTitle);
            if (Pid == 0) throw new InvalidOperationException("no session file with the probe's session id from Windows Terminal");
        }

        void Create(string args, bool inherit, uint flags, ref StartupInfoEx si)
        {
            if (!CreateProcessW(null, $"\"{Claude}\" {args}", 0, 0, inherit, flags, 0, Environment.CurrentDirectory, ref si, out var pi))
                throw new InvalidOperationException("CreateProcess " + Marshal.GetLastWin32Error());
            Pid = pi.Pid; CloseHandle(pi.Process); CloseHandle(pi.Thread);
        }

        public void Kill()
        {
            if (Pid == 0) return;
            using var p = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {Pid}") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(15_000);
            Pid = 0;
        }

        public void Dispose()
        {
            Kill();
            if (_pc != 0) { ClosePseudoConsole(_pc); _pc = 0; }
            if (_wtTitle is not null)
            {
                Thread.Sleep(500);
                var w = _wtWindow != 0 ? _wtWindow : FindWindowW("CASCADIA_HOSTING_WINDOW_CLASS", _wtTitle);
                if (w != 0) PostMessageW(w, 0x0010 /* WM_CLOSE */, 0, 0);
            }
        }
    }

    // ---- native
    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    struct Rec { [FieldOffset(0)] public ushort Type; [FieldOffset(4)] public int Down; [FieldOffset(8)] public ushort Repeat; [FieldOffset(10)] public ushort Vk; [FieldOffset(12)] public ushort Scan; [FieldOffset(14)] public char Char; [FieldOffset(16)] public uint Ctrl; }
    [StructLayout(LayoutKind.Sequential)] struct BufferInfo { public short SizeX, SizeY, CursorX, CursorY; public ushort Attributes; public short WindowLeft, WindowTop, WindowRight, WindowBottom, MaxX, MaxY; }
    [StructLayout(LayoutKind.Sequential)] struct AllocOptions { public int Mode; public int UseShowWindow; public ushort ShowWindow; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct StartupInfo { public int cb; public string? lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public nint lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo Info; public nint AttributeList; }
    [StructLayout(LayoutKind.Sequential)] struct ProcInfo { public nint Process, Thread; public int Pid, Tid; }
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] static extern int AllocConsoleWithOptions(in AllocOptions o, out int result);
    [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(nint h, bool add);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateFileW(string name, uint access, uint share, nint sa, uint disp, uint flags, nint tmpl);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] static extern bool GetNumberOfConsoleInputEvents(nint h, out uint n);
    [DllImport("kernel32.dll")] static extern bool SetHandleInformation(nint h, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteConsoleInputW(nint h, Rec[] recs, uint n, out uint written);
    [DllImport("kernel32.dll")] static extern bool GetConsoleScreenBufferInfo(nint h, out BufferInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool ReadConsoleOutputCharacterW(nint h, StringBuilder sb, uint len, uint coord, out uint read);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern short VkKeyScanW(char c);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string? app, string cmd, nint pa, nint ta, bool inherit, uint flags, nint env, string cwd, ref StartupInfoEx si, out ProcInfo pi);
    [DllImport("kernel32.dll")] static extern bool CreatePipe(out nint r, out nint w, nint sa, int size);
    [DllImport("kernel32.dll")] static extern int CreatePseudoConsole(uint size, nint input, nint output, uint flags, out nint hpc);
    [DllImport("kernel32.dll")] static extern void ClosePseudoConsole(nint hpc);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attr, nint value, nint size, nint prev, nint ret);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string cls, string title);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
}
