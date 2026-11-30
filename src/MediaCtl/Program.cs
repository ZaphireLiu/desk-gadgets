using DeskGadgets;

namespace MediaCtl;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        ConsoleBridge.EnsureConsole();
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        if (args.Length == 0)
        {
            Usage();
            return 2;
        }

        string command = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray());
        bool json = options.ContainsKey("json");
        string? app = GetOption(options, "app");

        try
        {
            return command switch
            {
                "list" => await List(json),
                "playpause" or "toggle" => await Action(json, "playpause", app),
                "next" => await Action(json, "next", app),
                "prev" or "previous" => await Action(json, "prev", app),
                "stop" => await Action(json, "stop", app),
                "help" or "-h" or "--help" => Help(),
                _ => Unknown(command),
            };
        }
        catch (Exception ex)
        {
            WriteJsonOrError(json, false, command, ex.Message);
            return 1;
        }
    }

    private static async Task<int> List(bool json)
    {
        var sessions = await Smtc.ListAsync();
        if (json)
        {
            string items = string.Join(",", sessions.Select(s =>
                $"{{\"app\":{Json.Str(s.App)},\"status\":{Json.Str(s.Status)},\"title\":{Json.Str(s.Title)}}}"));

            WriteJson($"{{\"ok\":true,\"sessions\":[{items}]}}");
        }
        else if (sessions.Count == 0)
        {
            Console.WriteLine("no media sessions");
        }
        else
        {
            foreach (var session in sessions)
                Console.WriteLine($"{session.App}\t{session.Status}\t{session.Title}");
        }

        return 0;
    }

    private static async Task<int> Action(bool json, string command, string? app)
    {
        var (ok, appId, status) = await Smtc.ActionAsync(command, app);

        if (string.IsNullOrEmpty(appId))
        {
            if (json)
                WriteJson($"{{\"ok\":false,\"action\":{Json.Str(command)},\"error\":\"no media session\"}}");
            else
                Console.Error.WriteLine("no media session");
            return 3;
        }

        if (json)
        {
            WriteJson(
                $"{{\"ok\":{(ok ? "true" : "false")},\"action\":{Json.Str(command)}," +
                $"\"app\":{Json.Str(appId)},\"status\":{Json.Str(status)}," +
                $"\"error\":{Json.Str(ok ? null : "action rejected")}}}");
        }
        else if (ok)
        {
            Console.WriteLine($"{command}: ok ({appId}, {status})");
        }
        else
        {
            Console.Error.WriteLine($"{command}: rejected ({appId}, {status})");
        }

        return ok ? 0 : 1;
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
            mediactl - SMTC media control (medium IL, no admin)

              mediactl list [--json]
              mediactl playpause [--app SUBSTRING] [--json]
              mediactl next     [--app SUBSTRING] [--json]
              mediactl prev     [--app SUBSTRING] [--json]
              mediactl stop     [--app SUBSTRING] [--json]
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

    private static void WriteJson(string json)
        => Console.WriteLine(json);

    private static void WriteJsonOrError(bool json, bool ok, string action, string error)
    {
        if (json)
            WriteJson(
                $"{{\"ok\":{(ok ? "true" : "false")},\"action\":{Json.Str(action)},\"error\":{Json.Str(error)}}}");
        else
            Console.Error.WriteLine($"{action}: {error}");
    }
}
