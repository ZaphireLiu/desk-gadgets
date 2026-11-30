using System.Runtime.InteropServices;

namespace DeskGadgets;

internal static class ConsoleBridge
{
    private const uint AttachParentProcess = 0xFFFFFFFF;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;

    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypePipe = 0x0003;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr hFile);

    private static bool IsRedirected(int stdHandle)
    {
        uint type = GetFileType(GetStdHandle(stdHandle));
        return type == FileTypeDisk || type == FileTypePipe;
    }

    /// <summary>
    /// A WinExe has no console window. When launched from a terminal, attach to
    /// the parent console so stdout/stderr still work; when launched by the
    /// console software (no console), do nothing and no window appears.
    /// Redirected (file/pipe) handles are preserved and never replaced.
    /// </summary>
    public static void EnsureConsole()
    {
        if (GetConsoleWindow() != IntPtr.Zero) return;

        bool stdoutRedirected = IsRedirected(StdOutputHandle);
        bool stderrRedirected = IsRedirected(StdErrorHandle);
        if (stdoutRedirected && stderrRedirected) return;

        if (!AttachConsole(AttachParentProcess)) return;

        try
        {
            if (!stdoutRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            if (!stderrRedirected)
                Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
        }
        catch
        {
            // No usable standard handles; output is simply discarded.
        }
    }
}
