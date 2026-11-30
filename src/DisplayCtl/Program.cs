using DeskGadgets;

namespace DisplayCtl;

internal static class Program
{
    private static int Main(string[] args)
    {
        bool isWatchdog = args.Length > 0 &&
            args[0].Equals("__watchdog", StringComparison.OrdinalIgnoreCase);
        if (!isWatchdog)
        {
            ConsoleBridge.EnsureConsole();
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        }

        if (args.Length == 0)
        {
            Usage();
            return 2;
        }

        string command = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray());
        bool json = options.ContainsKey("json");

        string statePath = GetOption(options, "file")
            ?? GetOption(options, "state")
            ?? DefaultStatePath();
        string leasePath = GetOption(options, "lease") ?? DefaultLeasePath();

        try
        {
            return command switch
            {
                "status" => Status(json),
                "off" => Off(json, statePath, leasePath, GetInt(options, "revert-after", 0)),
                "on" => On(json, statePath, leasePath),
                "save" => Save(json, statePath),
                "restore" => Restore(json, statePath),
                "keepalive" => Keepalive(json, leasePath),
                "__watchdog" => Watchdog(options),
                "help" or "-h" or "--help" => Help(),
                _ => Unknown(command),
            };
        }
        catch (Exception ex)
        {
            WriteResult(json, false, command, ex.Message);
            return 1;
        }
    }

    private static int Status(bool json)
    {
        var entries = DisplayTopology.GetStatus();
        if (json)
        {
            bool vddOnly = entries.Count > 0 && entries.All(e => e.Vdd);
            string paths = string.Join(",", entries.Select(e =>
                $"{{\"name\":{Json.Str(e.Name)},\"target\":{e.Target},\"source\":{e.Source}," +
                $"\"width\":{e.Width},\"height\":{e.Height},\"x\":{e.X},\"y\":{e.Y}," +
                $"\"vdd\":{(e.Vdd ? "true" : "false")}}}"));

            WriteJson(
                $"{{\"ok\":true,\"vddOnly\":{(vddOnly ? "true" : "false")},\"paths\":[{paths}]}}");
        }
        else
        {
            foreach (var entry in entries)
            {
                Console.WriteLine(
                    $"path target={entry.Target} source={entry.Source} name=\"{entry.Name}\" " +
                    $"{entry.Width}x{entry.Height} pos=({entry.X},{entry.Y}) vdd={entry.Vdd}");
            }
        }

        return 0;
    }

    private static int Off(bool json, string statePath, string leasePath, int revertAfterSeconds)
    {
        var result = DisplayTopology.Off(statePath, leasePath, revertAfterSeconds);
        WriteResult(json, result.Ok, "off", result.Error);
        return result.Ok ? 0 : 1;
    }

    private static int On(bool json, string statePath, string leasePath)
    {
        var result = DisplayTopology.On(statePath, leasePath);
        WriteResult(json, result.Ok, "on", result.Error);
        return result.Ok ? 0 : 1;
    }

    private static int Save(bool json, string statePath)
    {
        DisplayTopology.SaveState(statePath);
        WriteResult(json, true, "save", null);
        return 0;
    }

    private static int Restore(bool json, string statePath)
    {
        int rc = DisplayTopology.RestoreState(statePath);
        if (rc == 0)
        {
            WriteResult(json, true, "restore", null);
            return 0;
        }

        WriteResult(json, false, "restore", $"SetDisplayConfig rc={rc}");
        return 1;
    }

    private static int Keepalive(bool json, string leasePath)
    {
        DisplayTopology.TouchLease(leasePath);
        WriteResult(json, true, "keepalive", null);
        return 0;
    }

    private static int Watchdog(Dictionary<string, string?> options)
    {
        int seconds = GetInt(options, "seconds", 30);
        string? lease = GetOption(options, "lease");
        string? state = GetOption(options, "state");
        if (lease is null || state is null)
        {
            Console.Error.WriteLine("__watchdog requires --lease and --state");
            return 2;
        }

        return DisplayTopology.Watchdog(seconds, lease, state);
    }

    private static int Help()
    {
        Usage();
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"unknown command: {command}");
        Usage();
        return 2;
    }

    private static void Usage()
    {
        Console.Error.WriteLine(
            """
            displayctl - display topology helper (medium IL, no admin)

              displayctl status [--json]
              displayctl off   [--revert-after N] [--file PATH] [--lease PATH] [--json]
              displayctl on    [--file PATH] [--lease PATH] [--json]
              displayctl save  [--file PATH] [--json]
              displayctl restore [--file PATH] [--json]
              displayctl keepalive [--lease PATH] [--json]

            --revert-after N : run a detached watchdog; restore after N seconds
                               unless 'keepalive' refreshes the lease.
            """);
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal)) continue;

            string key = arg[2..];
            if (key.Length == 0) continue;

            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = args[++i];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static string? GetOption(Dictionary<string, string?> options, string key)
        => options.TryGetValue(key, out string? value) ? value : null;

    private static int GetInt(Dictionary<string, string?> options, string key, int defaultValue)
        => options.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed)
            ? parsed
            : defaultValue;

    private static string DefaultDir()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "desk-gadgets");

    private static string DefaultStatePath() => Path.Combine(DefaultDir(), "display-state.bin");

    private static string DefaultLeasePath() => Path.Combine(DefaultDir(), "display-state.lease");

    private static void WriteJson(string json) => Console.WriteLine(json);

    private static void WriteResult(bool json, bool ok, string action, string? error)
    {
        if (json)
        {
            WriteJson(
                $"{{\"ok\":{(ok ? "true" : "false")},\"action\":{Json.Str(action)},\"error\":{Json.Str(error)}}}");
        }
        else if (ok)
        {
            Console.WriteLine($"{action}: ok");
        }
        else
        {
            Console.Error.WriteLine($"{action}: {error}");
        }
    }
}
