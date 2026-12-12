namespace HomeDockServer.Updater
{
    public record RemoteManifestInfo(string Name, string Version, string Author);

    public record UpdateCheckResult(
        bool IsUpdateAvailable,
        string CurrentVersion,
        string RemoteVersion,
        string StatusMessage);

    public record UpdateProgressInfo(
        string Message,
        int Percentage = 0,
        bool IsIndeterminate = false);
}
