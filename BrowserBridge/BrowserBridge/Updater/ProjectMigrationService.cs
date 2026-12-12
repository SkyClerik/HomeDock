using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HomeDockServer.Updater
{
    /// <summary>
    /// Сервис миграции данных пользователя из текущей версии в скачанную новую версию.
    /// </summary>
    public class ProjectMigrationService
    {
        private static readonly HashSet<string> EngineTabFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "tab.html", "tab.js", "tab.css", "manifest.json"
        };

        private static readonly Regex MetaTitleReadRegex = new(
            "<meta\\s+name=['\"]tab-title['\"]\\s+content=['\"](.*?)['\"]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MetaTitleReplaceRegex = new(
            "(<meta\\s+name=['\"]tab-title['\"]\\s+content=['\"])(.*?)(['\"])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Собирает готовую обновленную версию во временной директории и возвращает путь к ней и её версию.
        /// </summary>
        public (string BuiltDir, string NewVersion) BuildMigratedVersion(
            string currentAppDir,
            string extractedTempRoot,
            IProgress<UpdateProgressInfo>? progress = null)
        {
            progress?.Report(new UpdateProgressInfo("Поиск структуры новой версии...", 100, true));
            string newSourceDir = FindProjectRoot(extractedTempRoot)
                ?? throw new DirectoryNotFoundException("В скачанном архиве не найден корень проекта (index.html + manifest.json).");

            string newVersion = ReadManifestVersion(Path.Combine(newSourceDir, "manifest.json"));
            string cleanVer = Regex.Replace(newVersion, @"[^0-9a-zA-Z._-]", "");
            string stagingDir = Path.Combine(Path.GetDirectoryName(extractedTempRoot)!, $"HomeDock v{cleanVer}");

            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, true);

            progress?.Report(new UpdateProgressInfo("Копирование файлов новой версии...", 100, true));
            CopyDirectoryRecursive(newSourceDir, stagingDir);
            CopyCurrentExecutableIfMissing(currentAppDir, stagingDir);

            progress?.Report(new UpdateProgressInfo("Перенос общих настроек и скриптов...", 100, true));
            string oldSettings = Path.Combine(currentAppDir, "settings.json");
            if (File.Exists(oldSettings))
                File.Copy(oldSettings, Path.Combine(stagingDir, "settings.json"), true);

            string oldBats = Path.Combine(currentAppDir, "bats");
            if (Directory.Exists(oldBats))
                CopyDirectoryRecursive(oldBats, Path.Combine(stagingDir, "bats"));

            progress?.Report(new UpdateProgressInfo("Миграция вкладок и пользовательских данных...", 100, true));
            MigrateTabs(currentAppDir, stagingDir);

            return (stagingDir, cleanVer);
        }

        /// <summary>
        /// Ищет корень проекта по наличию index.html и manifest.json (до 3 уровней вглубь).
        /// </summary>
        private string? FindProjectRoot(string searchRoot, int currentDepth = 0)
        {
            if (currentDepth > 3 || !Directory.Exists(searchRoot))
                return null;

            bool hasIndex = File.Exists(Path.Combine(searchRoot, "index.html"));
            bool hasManifest = File.Exists(Path.Combine(searchRoot, "manifest.json"));

            if (hasIndex && hasManifest)
                return searchRoot;

            foreach (string subDir in Directory.GetDirectories(searchRoot))
            {
                string? found = FindProjectRoot(subDir, currentDepth + 1);
                if (found != null)
                    return found;
            }

            return null;
        }

        private string ReadManifestVersion(string manifestPath)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("version", out var v))
                    return v.GetString()?.Trim() ?? "0.0.0";
            }
            catch { }
            return "0.0.0";
        }

        private void CopyCurrentExecutableIfMissing(string currentAppDir, string stagingDir)
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
                return;

            string exeName = Path.GetFileName(currentExe);
            string targetExe = Path.Combine(stagingDir, exeName);
            if (!File.Exists(targetExe))
                File.Copy(currentExe, targetExe, true);
        }

        private void MigrateTabs(string oldProjDir, string newProjDir)
        {
            var templatesIndex = BuildTemplateIndex(Path.Combine(newProjDir, ServerConfig.TemplatesDir));
            string oldTabsDir = Path.Combine(oldProjDir, ServerConfig.TabsDir);
            string resTabsDir = Path.Combine(newProjDir, ServerConfig.TabsDir);
            Directory.CreateDirectory(resTabsDir);

            if (!Directory.Exists(oldTabsDir))
                return;

            foreach (string oldTabPath in Directory.GetDirectories(oldTabsDir).OrderBy(x => x))
            {
                string folderName = Path.GetFileName(oldTabPath);
                string newTabPath = Path.Combine(resTabsDir, folderName);
                string? tplId = ReadTabTemplateId(Path.Combine(oldTabPath, "manifest.json"));

                if (!string.IsNullOrEmpty(tplId) && templatesIndex.TryGetValue(tplId, out string? archivePath))
                {
                    Directory.CreateDirectory(newTabPath);
                    ExtractArchive(archivePath, newTabPath);

                    string oldTitle = ReadTabTitle(Path.Combine(oldTabPath, "tab.html"));
                    WriteTabTitle(Path.Combine(newTabPath, "tab.html"), oldTitle);
                    CopyUserTabFiles(oldTabPath, newTabPath);
                }
                else
                {
                    CopyDirectoryRecursive(oldTabPath, newTabPath);
                }
            }
        }

        private Dictionary<string, string> BuildTemplateIndex(string templatesDir)
        {
            var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(templatesDir))
                return index;

            foreach (string filePath in Directory.GetFiles(templatesDir))
            {
                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                string? id = null;

                if (ext == ".zip")
                {
                    try
                    {
                        using ZipArchive zf = ZipFile.OpenRead(filePath);
                        var entry = zf.Entries.FirstOrDefault(e => e.FullName.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase));
                        if (entry != null)
                        {
                            using var stream = entry.Open();
                            using var doc = JsonDocument.Parse(stream);
                            if (doc.RootElement.TryGetProperty("id", out var idProp))
                                id = idProp.GetString();
                        }
                    }
                    catch { }
                }
                else if (ext == ".rar")
                {
                    foreach (string exe in new string[] { "unrar", "rar" })
                    {
                        try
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
                                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                                        id = idProp.GetString();
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (!string.IsNullOrWhiteSpace(id))
                    index.Add(id, filePath);
            }

            return index;
        }

        private string? ReadTabTemplateId(string manifestPath)
        {
            if (!File.Exists(manifestPath))
                return null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                return doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
            }
            catch
            {
                return null;
            }
        }

        private string ReadTabTitle(string tabHtmlPath)
        {
            if (!File.Exists(tabHtmlPath))
                return string.Empty;

            var match = MetaTitleReadRegex.Match(File.ReadAllText(tabHtmlPath));
            if (!match.Success)
                return string.Empty;

            int index = 0;
            foreach (Group g in match.Groups)
            {
                if (index == 1)
                    return g.Value;
                index++;
            }

            return string.Empty;
        }

        private void WriteTabTitle(string tabHtmlPath, string title)
        {
            if (string.IsNullOrWhiteSpace(title) || !File.Exists(tabHtmlPath))
                return;

            string html = File.ReadAllText(tabHtmlPath);
            string quote = ((char)34).ToString();
            string safeTitle = title.Replace(quote, "&quot;");

            if (MetaTitleReplaceRegex.IsMatch(html))
            {
                html = MetaTitleReplaceRegex.Replace(
                    html,
                    m =>
                    {
                        string g1 = string.Empty;
                        string g3 = string.Empty;
                        int idx = 0;
                        foreach (Group g in m.Groups)
                        {
                            if (idx == 1) g1 = g.Value;
                            if (idx == 3) g3 = g.Value;
                            idx++;
                        }
                        return g1 + safeTitle + g3;
                    },
                    1);
            }
            else
            {
                html = $"<meta name={quote}tab-title{quote} content={quote}{safeTitle}{quote}>\n" + html;
            }

            File.WriteAllText(tabHtmlPath, html);
        }

        private void CopyUserTabFiles(string oldTabDir, string newTabDir)
        {
            foreach (string file in Directory.GetFiles(oldTabDir))
            {
                string fileName = Path.GetFileName(file);
                if (!EngineTabFiles.Contains(fileName))
                    File.Copy(file, Path.Combine(newTabDir, fileName), true);
            }
            foreach (string dir in Directory.GetDirectories(oldTabDir))
            {
                string dirName = Path.GetFileName(dir);
                if (!EngineTabFiles.Contains(dirName))
                    CopyDirectoryRecursive(dir, Path.Combine(newTabDir, dirName));
            }
        }
        private void ExtractArchive(string archivePath, string targetDir)
        {
            string ext = Path.GetExtension(archivePath).ToLowerInvariant();
            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, targetDir, true);
                return;
            }

            if (ext == ".rar")
            {
                string q = ((char)34).ToString();
                string[] rarTools = new string[] { "unrar", "rar" };
                foreach (string exe in rarTools)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = string.Concat("x -y ", q, archivePath, q, " ", q, targetDir, Path.DirectorySeparatorChar, q),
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
                throw new InvalidOperationException($"Для распаковки {archivePath} нужен WinRAR/UnRAR в PATH.");
            }
        }

        public static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(destinationDir, Path.GetFileName(file)), true);
            foreach (string subDir in Directory.GetDirectories(sourceDir))
                CopyDirectoryRecursive(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
        }
    }
}