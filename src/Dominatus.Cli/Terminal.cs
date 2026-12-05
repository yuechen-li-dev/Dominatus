using System.Runtime.InteropServices;

namespace Dominatus.Cli;

// GNU Readline owns editing, history, redisplay, paste and terminal setup on Linux.
// Callback mode lets the existing owner loop progress while the line is being edited.
internal sealed class Terminal : IDisposable
{
    private readonly Queue<string?> _lines = new();
    private readonly LineCallback _callback;
    private bool _installed;
    public Terminal()
    {
        if (!OperatingSystem.IsLinux() || Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new CliError("Interactive mode needs a Linux terminal with libreadline.so.8; use --prompt for headless execution.");
        if (!NativeLibrary.TryLoad("libreadline.so.8", out var handle))
            throw new CliError("Interactive mode requires system libreadline.so.8.");
        try
        {
            Marshal.WriteInt32(NativeLibrary.GetExport(handle, "rl_catch_signals"), 0);
            _callback = OnLine;
            Install("> ");
        }
        finally { NativeLibrary.Free(handle); }
    }

    private void OnLine(nint line)
    {
        if (line == 0) { _lines.Enqueue(null); return; }
        try
        {
            string text = Marshal.PtrToStringUTF8(line) ?? "";
            if (text.Length > 0) AddHistory(text);
            _lines.Enqueue(text);
        }
        finally { Free(line); }
    }

    private void Install(string prompt)
    {
        InstallCallback(prompt, _callback);
        _installed = true;
        Flush(0);
    }

    public bool TryRead(out string? line)
    {
        if (_lines.TryDequeue(out line)) return true;
        var descriptor = new PollFd { Fd = 0, Events = 1 };
        if (Poll(ref descriptor, 1, 0) > 0 && (descriptor.Revents & (1 | 16)) != 0) ReadChar();
        return _lines.TryDequeue(out line);
    }

    public void Write(string text)
    {
        ClearVisibleLine();
        Flush(0);
        Console.WriteLine(text);
        Console.Out.Flush();
        OnNewLine();
        Redisplay();
        Flush(0);
    }

    public void Dispose()
    {
        if (!_installed) return;
        RemoveCallback();
        _installed = false;
        Flush(0);
        Console.WriteLine();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LineCallback(nint line);
    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events, Revents; }
    [DllImport("libreadline.so.8", EntryPoint = "rl_callback_handler_install")]
    private static extern void InstallCallback([MarshalAs(UnmanagedType.LPUTF8Str)] string prompt, LineCallback callback);
    [DllImport("libreadline.so.8", EntryPoint = "rl_callback_handler_remove")] private static extern void RemoveCallback();
    [DllImport("libreadline.so.8", EntryPoint = "rl_callback_read_char")] private static extern void ReadChar();
    [DllImport("libreadline.so.8", EntryPoint = "rl_clear_visible_line")] private static extern int ClearVisibleLine();
    [DllImport("libreadline.so.8", EntryPoint = "rl_on_new_line")] private static extern int OnNewLine();
    [DllImport("libreadline.so.8", EntryPoint = "rl_redisplay")] private static extern void Redisplay();
    [DllImport("libreadline.so.8", EntryPoint = "add_history")] private static extern void AddHistory([MarshalAs(UnmanagedType.LPUTF8Str)] string history);
    [DllImport("libc", EntryPoint = "poll")] private static extern int Poll(ref PollFd fd, nuint count, int timeout);
    [DllImport("libc", EntryPoint = "free")] private static extern void Free(nint p);
    [DllImport("libc", EntryPoint = "fflush")] private static extern int Flush(nint p);
}
