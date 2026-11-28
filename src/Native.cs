using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Ccclear;

/// <summary>The real target process: OpenProcess held for the whole run, its image, start time, user and Windows session.</summary>
internal sealed class WindowsProcessProbe : IProcessProbe
{
    const uint QueryLimited = 0x1000, Synchronize = 0x00100000;

    readonly string _sessions;

    public WindowsProcessProbe()
    {
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        _sessions = Path.Combine(config, "sessions");
    }

    public IDisposable? Hold(int pid, long procStart, out string? reason)
    {
        var h = OpenProcess(QueryLimited | Synchronize, false, (uint)pid);
        if (h.IsInvalid) { reason = $"pid {pid} cannot be opened (error {Marshal.GetLastPInvokeError()})"; h.Dispose(); return null; }
        try
        {
            if (WaitForSingleObject(h, 0) == 0) { reason = $"pid {pid} has ended"; h.Dispose(); return null; }
            if (!GetProcessTimes(h, out var created, out _, out _, out _)) { reason = $"pid {pid} start time unreadable"; h.Dispose(); return null; }
            if (created != procStart) { reason = $"pid {pid} started at {created}, not {procStart} (another process)"; h.Dispose(); return null; }
            var image = new StringBuilder(1024); int len = image.Capacity;
            if (!QueryFullProcessImageNameW(h, 0, image, ref len)) { reason = $"pid {pid} image unreadable"; h.Dispose(); return null; }
            var name = Path.GetFileName(image.ToString(0, len));
            if (!ClaudeImage.Is(name)) { reason = $"pid {pid} is {name}, not claude.exe or claude.exe.old.<n>.<n>"; h.Dispose(); return null; }
            if (!ProcessIdToSessionId((uint)pid, out var theirs) || !ProcessIdToSessionId((uint)Environment.ProcessId, out var ours) || theirs != ours)
            { reason = $"pid {pid} is not in this Windows session"; h.Dispose(); return null; }
            var user = UserSid(h);
            string? mine;
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
                mine = UserSid(new SafeProcessHandle(me.Handle, false));
            if (user is null || user != mine)
            { reason = $"pid {pid} runs as {user ?? "an unreadable user"}, not as this user"; h.Dispose(); return null; }
            reason = null;
            return h;
        }
        catch { h.Dispose(); throw; }
    }

    public IDisposable? Exclusive(int pid, long procStart)
    {
        var m = new Mutex(false, $@"Local\ccclear-{pid}-{procStart}");
        try { if (m.WaitOne(0)) return new Owned(m); }
        catch (AbandonedMutexException) { return new Owned(m); } // the last holder died: the mutex is ours now
        m.Dispose();
        return null;
    }

    sealed class Owned(Mutex m) : IDisposable
    {
        public void Dispose() { m.ReleaseMutex(); m.Dispose(); }
    }

    public string? ReadSessionFile(int pid)
    {
        var path = Path.Combine(_sessions, pid + ".json");
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 3) return ""; // there but not readable (Claude Code rewriting it): not "no file"
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>The process's token user as an SID string, or null when it cannot be read.</summary>
    static string? UserSid(SafeProcessHandle process)
    {
        if (!OpenProcessToken(process, 0x0008 /* TOKEN_QUERY */, out var token)) return null;
        try
        {
            GetTokenInformation(token, 1 /* TokenUser */, 0, 0, out int size);
            if (size <= 0) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, size, out _)) return null;
                return new System.Security.Principal.SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { token.Dispose(); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle h, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(SafeProcessHandle h, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, nint info, int length, out int returned);
}

/// <summary>The real console: FreeConsole, AttachConsole, CONIN$ and CONOUT$.</summary>
internal sealed class WindowsTargetConsole : ITargetConsole
{
    nint _in = -1, _out = -1;

    delegate bool CtrlHandler(uint type);
    static readonly CtrlHandler Handler = OnCtrl; // a field: the delegate must outlive every call into it

    /// <summary>Called when the attached console closes, logs off or shuts down; Windows ends the helper soon after
    /// the handler returns, so this is where its one line is written.</summary>
    public static Action? Closing { get; set; }

    // Ctrl+C and Ctrl+Break in the target's console are not meant for the helper and are ignored.
    static bool OnCtrl(uint type)
    {
        if (type is 2 or 5 or 6) Closing?.Invoke();
        return true;
    }

    public bool Attach(int pid, out string? reason)
    {
        SetConsoleCtrlHandler(Handler, true); // before attaching: no moment with the default handler on that console
        FreeConsole(); // the helper's own console, if any: input must never go there
        if (!AttachConsole((uint)pid)) { reason = $"error {Marshal.GetLastPInvokeError()}"; return false; }
        _in = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0);
        int inError = _in == -1 ? Marshal.GetLastPInvokeError() : 0;
        _out = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
        int outError = _out == -1 ? Marshal.GetLastPInvokeError() : 0;
        if (_in == -1 || _out == -1) { reason = $"CONIN$ (error {inError}) or CONOUT$ (error {outError}) not opened"; Detach(); return false; }
        reason = null;
        return true;
    }

    public IReadOnlyList<int> ProcessList()
    {
        var list = new uint[256];
        uint n = GetConsoleProcessList(list, (uint)list.Length);
        return n == 0 || n > list.Length ? [] : list.Take((int)n).Select(x => (int)x).ToArray();
    }

    public IReadOnlyList<string> ReadWindow(out int cursorRow, out int cursorColumn)
    {
        if (!GetConsoleScreenBufferInfo(_out, out var info)) { cursorRow = cursorColumn = -1; return []; }
        var rows = new List<string>();
        for (int y = info.WindowTop; y <= info.WindowBottom; y++)
        {
            var buf = new char[info.SizeX];
            if (!ReadConsoleOutputCharacterW(_out, buf, (uint)buf.Length, (uint)(ushort)y << 16, out var read)) read = 0;
            rows.Add(new string(buf, 0, (int)Math.Min(read, (uint)buf.Length)).TrimEnd());
        }
        cursorRow = info.CursorY - info.WindowTop;
        cursorColumn = info.CursorX;
        return rows;
    }

    public int PendingInput() => GetNumberOfConsoleInputEvents(_in, out var n) ? (int)Math.Min(n, int.MaxValue) : -1;

    public void Write(IReadOnlyList<KeyStroke> keys)
    {
        var recs = new InputRecord[keys.Count * 2];
        for (int i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            uint ctrl = k.Ctrl ? 0x0008u : 0u; // LEFT_CTRL_PRESSED
            recs[2 * i] = new InputRecord { EventType = 1, KeyDown = 1, RepeatCount = 1, VirtualKey = k.VirtualKey, Char = k.Char, ControlKeyState = ctrl };
            recs[2 * i + 1] = recs[2 * i] with { KeyDown = 0 };
        }
        if (!WriteConsoleInputW(_in, recs, (uint)recs.Length, out var written) || written != recs.Length)
            throw new WriteFailedException($"WriteConsoleInput wrote {written} of {recs.Length} (error {Marshal.GetLastPInvokeError()})", (int)written);
    }

    public void Detach()
    {
        if (_in != -1) { CloseHandle(_in); _in = -1; }
        if (_out != -1) { CloseHandle(_out); _out = -1; }
        FreeConsole();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferInfo
    {
        public short SizeX, SizeY, CursorX, CursorY;
        public ushort Attributes;
        public short WindowLeft, WindowTop, WindowRight, WindowBottom;
        public short MaxX, MaxY;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    internal record struct InputRecord
    {
        [FieldOffset(0)] public ushort EventType;
        [FieldOffset(4)] public int KeyDown;
        [FieldOffset(8)] public ushort RepeatCount;
        [FieldOffset(10)] public ushort VirtualKey;
        [FieldOffset(12)] public ushort ScanCode;
        [FieldOffset(14)] public char Char;
        [FieldOffset(16)] public uint ControlKeyState;
    }

    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(CtrlHandler handler, bool add);
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] list, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateFileW(string name, uint access, uint share, nint sa, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] static extern bool GetConsoleScreenBufferInfo(nint h, out BufferInfo info);
    [DllImport("kernel32.dll")] static extern bool GetNumberOfConsoleInputEvents(nint h, out uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool ReadConsoleOutputCharacterW(nint h, [Out] char[] buffer, uint length, uint coord, out uint read);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteConsoleInputW(nint h, InputRecord[] records, uint count, out uint written);
}
