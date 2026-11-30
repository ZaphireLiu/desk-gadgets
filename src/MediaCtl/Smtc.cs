using Windows.Media.Control;

namespace MediaCtl;

internal sealed record SessionInfo(string App, string Status, string Title);

internal static class Smtc
{
    public static async Task<GlobalSystemMediaTransportControlsSessionManager> GetManagerAsync()
        => await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

    public static GlobalSystemMediaTransportControlsSession? Pick(
        GlobalSystemMediaTransportControlsSessionManager manager,
        string? app)
    {
        var sessions = manager.GetSessions();
        if (!string.IsNullOrWhiteSpace(app))
        {
            return sessions.FirstOrDefault(s =>
                s.SourceAppUserModelId.Contains(app, StringComparison.OrdinalIgnoreCase));
        }

        return manager.GetCurrentSession() ?? sessions.FirstOrDefault();
    }

    public static async Task<List<SessionInfo>> ListAsync()
    {
        var manager = await GetManagerAsync();
        var result = new List<SessionInfo>();

        foreach (var session in manager.GetSessions())
        {
            string title = string.Empty;
            try
            {
                var properties = await session.TryGetMediaPropertiesAsync();
                title = properties.Title ?? string.Empty;
            }
            catch
            {
                // Some sessions do not expose media properties.
            }

            result.Add(new SessionInfo(
                session.SourceAppUserModelId,
                session.GetPlaybackInfo().PlaybackStatus.ToString(),
                title));
        }

        return result;
    }

    public static async Task<(bool Ok, string App, string Status)> ActionAsync(string command, string? app)
    {
        var manager = await GetManagerAsync();
        var session = Pick(manager, app);
        if (session is null) return (false, string.Empty, string.Empty);

        bool ok = command switch
        {
            "playpause" => await session.TryTogglePlayPauseAsync(),
            "next" => await session.TrySkipNextAsync(),
            "prev" => await session.TrySkipPreviousAsync(),
            "stop" => await session.TryStopAsync(),
            _ => false,
        };

        if (ok) await Task.Delay(150);

        return (ok, session.SourceAppUserModelId, session.GetPlaybackInfo().PlaybackStatus.ToString());
    }
}
