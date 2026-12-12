using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HomeDockServer.Updater
{
    /// <summary>
    /// Сервис проверки обновлений на GitHub и скачивания архива релиза.
    /// </summary>
    public class GitHubUpdateService
    {
        private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(15) };

        public GitHubUpdateService()
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "HomeDock-Updater");
        }

        /// <summary>
        /// Запрашивает manifest.json с GitHub (с резервным каналом через GitHub API) и сравнивает версии.
        /// </summary>
        public async Task<UpdateCheckResult> CheckForUpdatesAsync()
        {
            try
            {
                string json = await FetchRemoteManifestJsonAsync();

                using JsonDocument doc = JsonDocument.Parse(json);
                string remoteRawVer = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "0.0.0" : "0.0.0";
                string remoteFormattedVer = remoteRawVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? remoteRawVer : $"v{remoteRawVer}";

                Version currentVer = ParseVersion(ServerConfig.AppVersion);
                Version remoteVer = ParseVersion(remoteRawVer);

                if (remoteVer > currentVer)
                {
                    return new UpdateCheckResult(
                        true,
                        ServerConfig.AppVersion,
                        remoteFormattedVer,
                        $"Доступна новая версия: {remoteFormattedVer}");
                }

                return new UpdateCheckResult(
                    false,
                    ServerConfig.AppVersion,
                    remoteFormattedVer,
                    "У вас установлена актуальная версия.");
            }
            catch (Exception ex)
            {
                string details = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                return new UpdateCheckResult(false, ServerConfig.AppVersion, "", $"Ошибка сети: {details}");
            }
        }

        /// <summary>
        /// Пытается скачать manifest.json напрямую с raw.githubusercontent, а при сбое — через GitHub API.
        /// </summary>
        private async Task<string> FetchRemoteManifestJsonAsync()
        {
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string repoOwnerAndName = "SkyClerik/HomeDock";

            // Попытка 1: Прямая ссылка на raw-файл
            string directUrl = $"{ServerConfig.UpdateManifestUrl}?t={timestamp}";

            try
            {
                return await _httpClient.GetStringAsync(directUrl);
            }
            catch
            {
                // Переходим к резервному способу через GitHub API
            }

            // Попытка 2: Официальный GitHub Contents API (возвращает файл в Base64)
            string apiHost = string.Concat("https://", "api.", "github", ".com");
            string apiUrl = $"{apiHost}/repos/{repoOwnerAndName}/contents/src/manifest.json?ref=main&t={timestamp}";

            string apiResponse = await _httpClient.GetStringAsync(apiUrl);
            using JsonDocument apiDoc = JsonDocument.Parse(apiResponse);

            if (apiDoc.RootElement.TryGetProperty("content", out var contentProp))
            {
                string base64 = (contentProp.GetString() ?? string.Empty).Replace("\n", "").Replace("\r", "");
                byte[] bytes = Convert.FromBase64String(base64);
                return System.Text.Encoding.UTF8.GetString(bytes);
            }

            throw new Exception("Не удалось извлечь содержимое manifest.json из ответа GitHub.");
        }

        /// <summary>
        /// Скачивает ZIP-архив ветки main по частям с отображением прогресса и распаковывает его.
        /// </summary>
        public async Task<string> DownloadAndExtractMainAsync(IProgress<UpdateProgressInfo>? progress = null)
        {
            string webHost = string.Concat("https://", "github", ".com");
            string zipUrl = !string.IsNullOrEmpty(ServerConfig.UpdateZipUrl)
                ? ServerConfig.UpdateZipUrl
                : $"{webHost}/SkyClerik/HomeDock/archive/refs/heads/main.zip";

            string tempRoot = Path.Combine(Path.GetTempPath(), $"HomeDockUpdate_{Guid.NewGuid():N}");
            string zipFilePath = Path.Combine(tempRoot, "update.zip");
            string extractDir = Path.Combine(tempRoot, "extracted");

            Directory.CreateDirectory(extractDir);

            progress?.Report(new UpdateProgressInfo("Подключение к GitHub...", 0, IsIndeterminate: true));

            using HttpResponseMessage response = await _httpClient.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream contentStream = await response.Content.ReadAsStreamAsync();
            await using FileStream fileStream = new(zipFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                await fileStream.WriteAsync(buffer, 0, bytesRead);
                totalRead += bytesRead;

                double mbRead = totalRead / (1024.0 * 1024.0);
                if (totalBytes.HasValue && totalBytes.Value > 0)
                {
                    int percent = (int)Math.Round((double)totalRead / totalBytes.Value * 100);
                    double mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                    progress?.Report(new UpdateProgressInfo($"Скачивание: {mbRead:F1} / {mbTotal:F1} МБ ({percent}%)", percent, false));
                }
                else
                {
                    progress?.Report(new UpdateProgressInfo($"Скачивание архива: {mbRead:F1} МБ...", 0, IsIndeterminate: true));
                }
            }

            fileStream.Close();

            progress?.Report(new UpdateProgressInfo("Распаковка архива...", 100, IsIndeterminate: true));
            ZipFile.ExtractToDirectory(zipFilePath, extractDir);

            return extractDir;
        }

        /// <summary>
        /// Преобразует строку версии ('v2.1.5' или '2.1') в объект System.Version.
        /// </summary>
        public static Version ParseVersion(string verStr)
        {
            var matches = Regex.Matches(verStr ?? string.Empty, @"\d+");
            var nums = matches.Cast<Match>().Select(m => int.Parse(m.Value)).ToList();

            int major = nums.Count > 0 ? nums.ElementAt(0) : 0;
            int minor = nums.Count > 1 ? nums.ElementAt(1) : 0;
            int build = nums.Count > 2 ? nums.ElementAt(2) : 0;
            int rev = nums.Count > 3 ? nums.ElementAt(3) : 0;

            return new Version(major, minor, build, rev);
        }
    }
}
