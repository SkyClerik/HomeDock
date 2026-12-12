using System.IO;
using System.Text.Json;

namespace HomeDockServer
{
    /// <summary>
    /// Единый источник данных, констант и сетевых настроек проекта.
    /// </summary>
    public static class ServerConfig
    {
        private const string ManifestFileName = "manifest.json";

        // Метаданные приложения
        public static string AppAuthor { get; private set; } = "SkyClerik";
        public static string AppName { get; private set; } = "Home DOCK";
        public static string AppVersion { get; private set; } = string.Empty;
        public static string AppDescription { get; private set; } = "Локальное стартовое окно и рабочий хаб для ссылок, софта и заметок";
        public static string AppRepository { get; private set; } = "https://github.com/SkyClerik/HomeDock";
        public static string UpdateManifestUrl { get; private set; } = "https://raw.githubusercontent.com/SkyClerik/HomeDock/refs/heads/main/src/manifest.json";
        public static string UpdateZipUrl { get; private set; } = "https://github.com/SkyClerik/HomeDock/archive/refs/heads/main.zip";

        public static string AppFullTitle => $"{AppAuthor} {AppName} {AppVersion}";
        public static string AppNameAndVersion => $"{AppName} {AppVersion}";

        // Сетевые настройки (значения по умолчанию, если в манифесте их нет)
        public static string Host { get; private set; } = "127.0.0.1";
        public static int Port { get; private set; } = 8080;
        public static string RunStatus { get; set; } = "active";

        // Директории проекта
        public const string TabsDir = "tabs";
        public const string TemplatesDir = "templates";
        public const string BackupsDir = "backups";
        public const string DeletedTabsDir = "deleted_tabs";
        public static readonly string TrashDir = Path.Combine(BackupsDir, DeletedTabsDir);

        public static readonly List<string> Subtitles = new()
        {
            "Мое личное стартовое окно для ссылок и софта.",
            "Центр управления полетами и полезными закладками.",
            "Все нужные инструменты под рукой в один клик.",
            "Локальный хаб для проектов, заметок и идей.",
            "Твое рабочее пространство без лишнего шума."
        };

        /// <summary>
        /// Читает manifest.json из рабочей директории и автоматически подставляет резервные значения.
        /// </summary>
        public static void LoadFromManifest()
        {
            string manifestPath = Path.Combine(AppContext.BaseDirectory, ManifestFileName);
            if (File.Exists(manifestPath))
            {
                try
                {
                    string json = File.ReadAllText(manifestPath);
                    using JsonDocument doc = JsonDocument.Parse(json);
                    JsonElement root = doc.RootElement;

                    // Чтение сетевых настроек
                    if (root.TryGetProperty("host", out var hostProp) && hostProp.ValueKind == JsonValueKind.String)
                    {
                        string? rawHost = hostProp.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawHost))
                            Host = rawHost;
                    }

                    if (root.TryGetProperty("port", out var portProp))
                    {
                        // Поддержка и числа (8080), и строки ("8080") на случай опечатки пользователя
                        if (portProp.ValueKind == JsonValueKind.Number && portProp.TryGetInt32(out int parsedPort))
                        {
                            if (parsedPort is >= 1 and <= 65535)
                                Port = parsedPort;
                        }
                        else if (portProp.ValueKind == JsonValueKind.String && int.TryParse(portProp.GetString()?.Trim(), out int strPort))
                        {
                            if (strPort is >= 1 and <= 65535)
                                Port = strPort;
                        }
                    }

                    if (root.TryGetProperty("run_status", out var runStatus) && !string.IsNullOrWhiteSpace(runStatus.GetString()))
                        RunStatus = runStatus.GetString()!.Trim();

                    if (root.TryGetProperty("author", out var author) && !string.IsNullOrWhiteSpace(author.GetString()))
                        AppAuthor = author.GetString()!.Trim();

                    if (root.TryGetProperty("name", out var name) && !string.IsNullOrWhiteSpace(name.GetString()))
                        AppName = name.GetString()!.Trim();

                    if (root.TryGetProperty("version", out var version) && !string.IsNullOrWhiteSpace(version.GetString()))
                    {
                        string rawVer = version.GetString()!.Trim();
                        AppVersion = rawVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? rawVer : $"v{rawVer}";
                    }

                    if (root.TryGetProperty("description", out var desc))
                        AppDescription = desc.GetString() ?? string.Empty;

                    if (root.TryGetProperty("repository", out var repo))
                    {
                        string rawRepo = repo.GetString()?.Trim().TrimEnd('/') ?? string.Empty;
                        if (rawRepo.Length > "https://github.com".Length && rawRepo.Contains("github.com"))
                            AppRepository = rawRepo;
                    }

                    if (root.TryGetProperty("update_manifest_url", out var manifestUrl))
                        UpdateManifestUrl = manifestUrl.GetString()?.Trim() ?? string.Empty;

                    if (root.TryGetProperty("update_zip_url", out var zipUrl))
                        UpdateZipUrl = zipUrl.GetString()?.Trim() ?? string.Empty;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Config] Не удалось прочитать {ManifestFileName}: {ex.Message}");
                }
            }
        }
    }
}
