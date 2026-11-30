using System.Diagnostics;
using System.Runtime.InteropServices;
using static DisplayCtl.DisplayConfigInterop;

namespace DisplayCtl;

internal sealed record PathEntry(
    string Name,
    uint Target,
    uint Source,
    uint Width,
    uint Height,
    int X,
    int Y,
    bool Vdd);

internal readonly record struct Result(bool Ok, string Error)
{
    public static Result Success() => new(true, string.Empty);
    public static Result Fail(string error) => new(false, error);
}

internal static class DisplayTopology
{
    private const uint StateMagic = 0x31444744; // "DGD1"
    private const int StateVersion = 1;
    private const int MaxPaths = 256;
    private const int MaxModes = 1024;

    public static List<PathEntry> GetStatus()
    {
        int rc = QueryActive(out var paths, out var modes);
        if (rc != 0) throw new InvalidOperationException($"QueryActive failed: {rc}");

        var result = new List<PathEntry>(paths.Length);
        foreach (var path in paths)
        {
            string name = GetTargetName(path.targetInfo);
            uint width = 0, height = 0;
            int x = 0, y = 0;

            uint idx = path.sourceInfo.modeInfoIdx;
            if (idx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID && idx < modes.Length)
            {
                var mode = modes[idx];
                if (mode.infoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    width = mode.sourceMode.width;
                    height = mode.sourceMode.height;
                    x = mode.sourceMode.position.x;
                    y = mode.sourceMode.position.y;
                }
            }

            result.Add(new PathEntry(
                name,
                path.targetInfo.id,
                path.sourceInfo.id,
                width,
                height,
                x,
                y,
                IsVddName(name)));
        }

        return result;
    }

    public static bool IsVddOnly()
    {
        var entries = GetStatus();
        return entries.Count > 0 && entries.All(e => e.Vdd);
    }

    public static bool HasPhysical()
    {
        return GetStatus().Any(e => !e.Vdd);
    }

    public static int DisableVddPath()
    {
        int rc = QueryActive(out var paths, out var modes);
        if (rc != 0) return rc;

        var kept = new List<DISPLAYCONFIG_PATH_INFO>(paths.Length);
        foreach (var path in paths)
        {
            if (!IsVddName(GetTargetName(path.targetInfo)))
                kept.Add(path);
        }

        if (kept.Count == 0) return -1;
        if (kept.Count == paths.Length) return 0;

        return SetDisplayConfig(
            (uint)kept.Count,
            kept.ToArray(),
            (uint)modes.Length,
            modes,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES);
    }

    public static void SaveState(string path)
    {
        int rc = QueryActive(out var paths, out var modes);
        if (rc != 0) throw new InvalidOperationException($"QueryActive failed: {rc}");
        WriteState(path, paths, modes);
    }

    public static int RestoreState(string path)
    {
        if (!File.Exists(path)) return -1;
        var (paths, modes) = ReadState(path);
        if (paths.Length == 0) return -1;

        return SetDisplayConfig(
            (uint)paths.Length,
            paths,
            (uint)modes.Length,
            modes,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES);
    }

    public static Result Off(string statePath, string leasePath, int revertAfterSeconds)
    {
        if (IsVddOnly()) return Result.Success();

        int rc = QueryActive(out var paths, out var modes);
        if (rc != 0) return Result.Fail($"QueryActive failed: {rc}");
        WriteState(statePath, paths, modes);

        RunDisplaySwitch("/external");
        if (!WaitFor(IsVddOnly, TimeSpan.FromSeconds(6)))
        {
            RunDisplaySwitch("/extend");
            DisableVddPath();
            return Result.Fail("DisplaySwitch /external did not reach VDD-only; physical displays restored");
        }

        if (revertAfterSeconds > 0)
        {
            TouchLease(leasePath);
            SpawnWatchdog(revertAfterSeconds, leasePath, statePath);
        }

        return Result.Success();
    }

    public static Result On(string statePath, string leasePath)
    {
        if (!IsVddOnly())
        {
            int rc0 = DisableVddPath();
            if (rc0 != 0) return Result.Fail($"DisableVddPath failed: {rc0}");
            TouchLease(leasePath);
            return Result.Success();
        }

        RunDisplaySwitch("/extend");
        if (!WaitFor(HasPhysical, TimeSpan.FromSeconds(6)))
            return Result.Fail("DisplaySwitch /extend did not restore a physical display");

        int rc = DisableVddPath();
        if (rc != 0) return Result.Fail($"DisableVddPath failed: {rc}");

        TouchLease(leasePath);
        return Result.Success();
    }

    public static void TouchLease(string leasePath)
    {
        string? dir = Path.GetDirectoryName(leasePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(leasePath, DateTime.UtcNow.ToString("O"));
        Log($"lease touched: {leasePath}");
    }

    public static int Watchdog(int seconds, string leasePath, string statePath)
    {
        Log($"watchdog start seconds={seconds} lease={leasePath} state={statePath}");

        while (true)
        {
            try
            {
                if (!IsVddOnly())
                {
                    Log("watchdog exit: vdd is not the only active display");
                    return 0;
                }
            }
            catch
            {
                // Display topology can be transiently unavailable; keep waiting.
            }

            if (!File.Exists(leasePath))
            {
                Log("watchdog: lease missing");
                RestoreOrOn(statePath, leasePath);
                return 0;
            }

            double age = (DateTime.UtcNow - File.GetLastWriteTimeUtc(leasePath)).TotalSeconds;
            Log($"watchdog check: age={age:F1}s");
            if (age > seconds)
            {
                Log($"watchdog: lease expired (age={age:F1}s > {seconds}s)");
                RestoreOrOn(statePath, leasePath);
                return 0;
            }

            Thread.Sleep(1000);
        }
    }

    private static void RestoreOrOn(string statePath, string leasePath)
    {
        try
        {
            int rc = RestoreState(statePath);
            Log($"restore state rc={rc}");
            if (rc == 0) return;
        }
        catch (Exception ex)
        {
            Log($"restore state failed: {ex.Message}");
        }

        var result = On(statePath, leasePath);
        Log($"watchdog on: ok={result.Ok} error={result.Error}");
    }

    private static void Log(string message)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "desk-gadgets");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "watchdog.log"),
                $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break the watchdog.
        }
    }

    private static void SpawnWatchdog(int seconds, string leasePath, string statePath)
    {
        var info = new ProcessStartInfo
        {
            // ShellExecute launches the watchdog as an independent process; the
            // caller must not wait for it (a console-attached child would keep
            // the caller alive until the watchdog exits).
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        string exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("cannot determine current executable");
        string[] argv = Environment.GetCommandLineArgs();

        string arguments =
            $"__watchdog --seconds {seconds} --lease \"{leasePath}\" --state \"{statePath}\"";

        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = exe;
            info.Arguments = $"\"{argv[0]}\" {arguments}";
        }
        else
        {
            info.FileName = exe;
            info.Arguments = arguments;
        }

        Process.Start(info);
    }

    private static void RunDisplaySwitch(string argument)
    {
        string exe = Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe");
        var info = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = argument,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(info);
        process?.WaitForExit(5000);
    }

    private static bool WaitFor(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (predicate()) return true;
            }
            catch
            {
                // Ignore transient failures while the display stack settles.
            }

            Thread.Sleep(250);
        }

        return false;
    }

    private static void WriteState(string path, DISPLAYCONFIG_PATH_INFO[] paths, DISPLAYCONFIG_MODE_INFO[] modes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(StateMagic);
        writer.Write(StateVersion);
        writer.Write(paths.Length);
        writer.Write(modes.Length);
        WriteBlittableArray(writer, paths);
        WriteBlittableArray(writer, modes);
    }

    private static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes) ReadState(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);

        uint magic = reader.ReadUInt32();
        int version = reader.ReadInt32();
        int pathCount = reader.ReadInt32();
        int modeCount = reader.ReadInt32();

        if (magic != StateMagic) throw new InvalidDataException("bad state magic");
        if (version != StateVersion) throw new InvalidDataException($"unsupported state version: {version}");
        if (pathCount < 0 || pathCount > MaxPaths) throw new InvalidDataException("bad path count");
        if (modeCount < 0 || modeCount > MaxModes) throw new InvalidDataException("bad mode count");

        var paths = ReadBlittableArray<DISPLAYCONFIG_PATH_INFO>(reader, pathCount);
        var modes = ReadBlittableArray<DISPLAYCONFIG_MODE_INFO>(reader, modeCount);
        return (paths, modes);
    }

    private static void WriteBlittableArray<T>(BinaryWriter writer, T[] values) where T : struct
    {
        if (values.Length == 0) return;

        int elementSize = Marshal.SizeOf<T>();
        var bytes = new byte[elementSize * values.Length];
        var handle = GCHandle.Alloc(values, GCHandleType.Pinned);
        try
        {
            Marshal.Copy(handle.AddrOfPinnedObject(), bytes, 0, bytes.Length);
        }
        finally
        {
            handle.Free();
        }

        writer.Write(bytes);
    }

    private static T[] ReadBlittableArray<T>(BinaryReader reader, int count) where T : struct
    {
        var values = new T[count];
        if (count == 0) return values;

        int elementSize = Marshal.SizeOf<T>();
        byte[] bytes = reader.ReadBytes(elementSize * count);
        if (bytes.Length != elementSize * count)
            throw new InvalidDataException("truncated state file");

        var handle = GCHandle.Alloc(values, GCHandleType.Pinned);
        try
        {
            Marshal.Copy(bytes, 0, handle.AddrOfPinnedObject(), bytes.Length);
        }
        finally
        {
            handle.Free();
        }

        return values;
    }
}
