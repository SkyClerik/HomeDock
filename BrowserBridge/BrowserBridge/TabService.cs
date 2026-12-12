using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HomeDockServer
{
    /// <summary>
    /// Сервис управления вкладками, шаблонами и файлами конфигурации.
    /// </summary>
    public partial class TabService
    {
        private static readonly List<string> ImageExtensions = new() { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

        private static readonly Regex MetaTitleReadRegex = new(
            "<meta\\s+name=[\"']tab-title[\"']\\s+content=[\"'](.*?)[\"']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MetaTitleReplaceRegex = new(
            "(<meta\\s+name=[\"']tab-title[\"']\\s+content=[\"'])(.*?)([\"'])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Сканирует директорию вкладок и извлекает их заголовки из tab.html.
        /// </summary>
        public List<TabInfo> GetTabs()
        {
            var result = new List<TabInfo>();
            if (!Directory.Exists(ServerConfig.TabsDir))
                return result;

            foreach (string folderPath in Directory.GetDirectories(ServerConfig.TabsDir).OrderBy(x => x))
            {
                string tabFile = Path.Combine(folderPath, "tab.html");
                if (!File.Exists(tabFile))
                    continue;

                string folderName = Path.GetFileName(folderPath);
                string title = ExtractTabTitle(tabFile, folderName);

                result.Add(new TabInfo(
                    Id: folderName,
                    Dir: $"{ServerConfig.TabsDir}/{folderName}",
                    File: $"{ServerConfig.TabsDir}/{folderName}/tab.html",
                    Title: title
                ));
            }
            return result;
        }

        /// <summary>
        /// Возвращает случайные обои из папки wallpapers конкретной вкладки.
        /// </summary>
        public string GetRandomWallpaperUrl(string? tabDir)
        {
            if (string.IsNullOrWhiteSpace(tabDir))
                return string.Empty;

            string normDir = Path.GetFullPath(tabDir);
            string baseTabsPath = Path.GetFullPath(ServerConfig.TabsDir);

            if (!normDir.StartsWith(baseTabsPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            string wpDir = Path.Combine(normDir, "wallpapers");
            if (!Directory.Exists(wpDir))
                return string.Empty;

            string[] images = Directory.GetFiles(wpDir)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToArray();

            if (images.Length == 0)
                return string.Empty;

            int randomIndex = Random.Shared.Next(images.Length);
            string chosenFile = Path.GetFileName(images.ElementAt(randomIndex));
            return $"{tabDir}/wallpapers/{Uri.EscapeDataString(chosenFile)}";
        }

        /// <summary>
        /// Возвращает список доступных шаблонов (.zip и .rar) и читает их manifest.json.
        /// </summary>
        public List<TemplateMetadata> GetTemplates()
        {
            var list = new List<TemplateMetadata>();
            if (!Directory.Exists(ServerConfig.TemplatesDir))
                return list;

            foreach (string filePath in Directory.GetFiles(ServerConfig.TemplatesDir).OrderBy(x => x))
            {
                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                if (ext is not (".zip" or ".rar"))
                    continue;

                string fileName = Path.GetFileName(filePath);
                string defaultName = Path.GetFileNameWithoutExtension(filePath);
                (string name, string desc) = ReadTemplateManifest(filePath, ext, defaultName);

                list.Add(new TemplateMetadata(fileName, name, desc));
            }
            return list;
        }

        /// <summary>
        /// Переименовывает папки вкладок согласно новому порядку (10_, 11_...) и обновляет их заголовки.
        /// </summary>
        public Dictionary<string, string> SaveTabsOrder(List<TabOrderItem> tabs)
        {
            if (!Directory.Exists(ServerConfig.TabsDir))
                throw new DirectoryNotFoundException("Директория вкладок не найдена.");

            var tempItems = new List<(int Index, string OldId, string TmpPath, string NewTitle)>();

            // Шаг 1: Временное переименование для исключения конфликтов имен
            for (int i = 0; i < tabs.Count; i++)
            {
                var item = tabs.ElementAt(i);
                string oldId = Path.GetFileName(item.Id.Trim());
                string oldPath = Path.Combine(ServerConfig.TabsDir, oldId);
                if (string.IsNullOrEmpty(oldId) || !Directory.Exists(oldPath))
                    continue;

                string tmpPath = Path.Combine(ServerConfig.TabsDir, $"__tmp_reorder_{i}_{oldId}");
                Directory.Move(oldPath, tmpPath);
                tempItems.Add((i, oldId, tmpPath, item.Title.Trim()));
            }

            // Шаг 2: Присвоение новых числовых префиксов и запись meta-заголовков
            var renamedMap = new Dictionary<string, string>();
            foreach (var (index, oldId, tmpPath, newTitle) in tempItems)
            {
                string baseSlug = Regex.Replace(oldId, @"^\d+_", "");
                string newId = $"{10 + index}_{baseSlug}";
                string newPath = Path.Combine(ServerConfig.TabsDir, newId);

                Directory.Move(tmpPath, newPath);
                renamedMap[oldId] = newId;

                if (!string.IsNullOrEmpty(newTitle))
                    UpdateTabMetaTitle(newPath, newTitle);
            }

            return renamedMap;
        }

        /// <summary>
        /// Удаляет вкладку безвозвратно или перемещает в корзину backups/deleted_tabs.
        /// </summary>
        public string DeleteTab(string id, string mode)
        {
            string tabId = Path.GetFileName(id.Trim());
            string targetPath = Path.Combine(ServerConfig.TabsDir, tabId);

            if (string.IsNullOrEmpty(tabId) || !Directory.Exists(targetPath))
                throw new DirectoryNotFoundException("Папка вкладки не найдена.");

            if (mode == "permanent")
            {
                Directory.Delete(targetPath, true);
                return "Вкладка удалена навсегда";
            }

            string trashDir = Path.Combine(ServerConfig.BackupsDir, ServerConfig.DeletedTabsDir);
            Directory.CreateDirectory(trashDir);

            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string destPath = Path.Combine(trashDir, $"{tabId}__{timestamp}");

            Directory.Move(targetPath, destPath);
            Directory.SetLastWriteTime(destPath, DateTime.Now);
            return $"Перемещено в {destPath}";
        }

        /// <summary>
        /// Сохраняет JSON-данные в файл вкладки или корневой settings.json.
        /// </summary>
        public void SaveJsonData(string relPath, object data)
        {
            string normPath = Path.GetFullPath(relPath);
            string baseTabsPath = Path.GetFullPath(ServerConfig.TabsDir);
            string rootSettingsPath = Path.GetFullPath("settings.json");

            bool isTabJson = normPath.StartsWith(baseTabsPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                             && normPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            bool isRootSettings = string.Equals(normPath, rootSettingsPath, StringComparison.OrdinalIgnoreCase);

            if (!isTabJson && !isRootSettings)
                throw new UnauthorizedAccessException("Недопустимый путь сохранения.");

            string? parentDir = Path.GetDirectoryName(normPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            File.WriteAllText(normPath, JsonSerializer.Serialize(data, options));
        }

        /// <summary>
        /// Создает новую вкладку путем распаковки шаблона из папки templates.
        /// </summary>
        public string CreateTabFromTemplate(CreateTabRequest req)
        {
            string archivePath = Path.Combine(ServerConfig.TemplatesDir, Path.GetFileName(req.Template.Trim()));
            if (string.IsNullOrWhiteSpace(req.Template) || !File.Exists(archivePath))
                throw new FileNotFoundException("Файл шаблона не найден.");

            string folderName = string.IsNullOrWhiteSpace(req.Folder)
                ? $"tab_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}"
                : req.Folder.Trim();

            folderName = Regex.Replace(folderName, @"[^a-zA-Z0-9_\-]", "_");
            string targetDir = Path.Combine(ServerConfig.TabsDir, folderName);

            if (Directory.Exists(targetDir))
                throw new InvalidOperationException($"Папка \"{folderName}\" уже существует!");

            Directory.CreateDirectory(targetDir);
            ExtractArchive(archivePath, targetDir);

            if (!string.IsNullOrWhiteSpace(req.Title))
                UpdateTabMetaTitle(targetDir, req.Title.Trim());

            return folderName;
        }

        private string ExtractTabTitle(string tabFile, string fallbackTitle)
        {
            try
            {
                string headChunk = File.ReadAllText(tabFile);
                if (headChunk.Length > 1024)
                    headChunk = headChunk.Substring(0, 1024);

                var match = MetaTitleReadRegex.Match(headChunk);
                if (match.Success && match.Groups.Count > 1)
                    return match.Groups.Cast<Group>().ElementAt(1).Value;

                return fallbackTitle;
            }
            catch
            {
                return fallbackTitle;
            }
        }

        private void UpdateTabMetaTitle(string tabFolderPath, string newTitle)
        {
            string tabHtmlPath = Path.Combine(tabFolderPath, "tab.html");
            if (!File.Exists(tabHtmlPath))
                return;

            string htmlText = File.ReadAllText(tabHtmlPath);
            string safeTitle = newTitle.Replace("\"", "&quot;");

            if (MetaTitleReplaceRegex.IsMatch(htmlText))
            {
                htmlText = MetaTitleReplaceRegex.Replace(
                    htmlText,
                    m =>
                    {
                        var groups = m.Groups.Cast<Group>().ToList();
                        return groups.ElementAt(1).Value + safeTitle + groups.ElementAt(3).Value;
                    },
                    1);
            }
            else
            {
                htmlText = $"<meta name=\"tab-title\" content=\"{safeTitle}\">\n" + htmlText;
            }

            File.WriteAllText(tabHtmlPath, htmlText);
        }

        private (string Name, string Description) ReadTemplateManifest(string filePath, string ext, string defaultName)
        {
            try
            {
                if (ext == ".zip")
                {
                    using ZipArchive archive = ZipFile.OpenRead(filePath);
                    var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                    {
                        using var stream = entry.Open();
                        using var doc = JsonDocument.Parse(stream);
                        string name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? defaultName : defaultName;
                        string desc = doc.RootElement.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                        return (name, desc);
                    }
                }
                else if (ext == ".rar")
                {
                    var rarTools = new List<string> { "unrar", "rar" };
                    foreach (string exe in rarTools)
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = exe,
                            Arguments = $"p -inul \"{filePath}\" manifest.json",
                            RedirectStandardOutput = true,
                            CreateNoWindow = true
                        };

                        using var proc = Process.Start(psi);
                        if (proc != null)
                        {
                            string output = proc.StandardOutput.ReadToEnd();
                            proc.WaitForExit();
                            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                            {
                                using var doc = JsonDocument.Parse(output);
                                string name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? defaultName : defaultName;
                                string desc = doc.RootElement.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                                return (name, desc);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Игнорируем битые архивы
            }

            return (defaultName, string.Empty);
        }

        private void ExtractArchive(string archivePath, string targetDir)
        {
            string ext = Path.GetExtension(archivePath).ToLowerInvariant();
            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, targetDir);
                return;
            }

            if (ext == ".rar")
            {
                var rarTools = new List<string> { "unrar", "rar" };
                foreach (string exe in rarTools)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = $"x -y \"{archivePath}\" \"{targetDir}{Path.DirectorySeparatorChar}\"",
                        CreateNoWindow = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        proc.WaitForExit();
                        if (proc.ExitCode == 0)
                            return;
                    }
                }
                throw new InvalidOperationException("Для распаковки .rar нужен WinRAR/UnRAR в PATH. Используйте .zip.");
            }
        }

    }
}