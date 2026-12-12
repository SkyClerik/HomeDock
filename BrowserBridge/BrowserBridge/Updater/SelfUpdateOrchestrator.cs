using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace HomeDockServer.Updater
{
    /// <summary>
    /// Координатор процесса самообновления, перезапуска и очистки старых версий в Корзину.
    /// </summary>
    public class SelfUpdateOrchestrator
    {
        private readonly GitHubUpdateService _githubService = new();
        private readonly ProjectMigrationService _migrationService = new();

        /// <summary>
        /// Выполняет полный цикл скачивания, миграции и запуска новой версии.
        /// </summary>
        public async Task PerformUpdateAndRestartAsync(IProgress<UpdateProgressInfo> progress, Action shutdownCurrentApp)
        {
            string currentAppDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            DirectoryInfo? parentDir = Directory.GetParent(currentAppDir);
            if (parentDir == null)
                throw new InvalidOperationException("Невозможно определить родительскую директорию для установки обновления.");

            string extractedRoot = await _githubService.DownloadAndExtractMainAsync(progress);

            var (stagingDir, newVersion) = await Task.Run(() =>
                _migrationService.BuildMigratedVersion(currentAppDir, extractedRoot, progress));

            progress.Report(new UpdateProgressInfo($"Установка в папку HomeDock v{newVersion}...", 100, true));
            string finalTargetDir = Path.Combine(parentDir.FullName, $"HomeDock v{newVersion}");

            if (string.Equals(finalTargetDir, currentAppDir, StringComparison.OrdinalIgnoreCase))
                finalTargetDir += "_new";

            if (Directory.Exists(finalTargetDir))
                Directory.Delete(finalTargetDir, true);

            ProjectMigrationService.CopyDirectoryRecursive(stagingDir, finalTargetDir);

            try { Directory.Delete(Path.GetDirectoryName(extractedRoot)!, true); } catch { }

            string exeName = Path.GetFileName(Environment.ProcessPath ?? "HomeDock.exe");
            string newExePath = Path.Combine(finalTargetDir, exeName);

            if (!File.Exists(newExePath))
                throw new FileNotFoundException($"Не найден исполняемый файл в новой версии: {newExePath}");

            progress.Report(new UpdateProgressInfo("Перезапуск в новую версию через 5 секунд...", 100, false));
            LaunchDelayedProcess(newExePath, finalTargetDir);

            shutdownCurrentApp();
        }

        /// <summary>
        /// Запускает процесс через cmd с задержкой 5 секунд, чтобы текущий процесс успел освободить порт и файлы.
        /// </summary>
        private void LaunchDelayedProcess(string exePath, string workingDir)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 5 /nobreak > nul && start \"\" /D \"{workingDir}\" \"{exePath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            Process.Start(psi);
        }

        /// <summary>
        /// Ищет в родительской папке старые версии Home DOCK (по manifest.json) и перемещает их в Корзину Windows.
        /// </summary>
        public static void MoveOldVersionsToRecycleBin()
        {
            try
            {
                string currentAppDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
                DirectoryInfo? parentDir = Directory.GetParent(currentAppDir);
                if (parentDir == null || !parentDir.Exists)
                    return;

                Version currentVer = GitHubUpdateService.ParseVersion(ServerConfig.AppVersion);

                foreach (DirectoryInfo siblingDir in parentDir.GetDirectories())
                {
                    if (string.Equals(siblingDir.FullName, currentAppDir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string manifestPath = Path.Combine(siblingDir.FullName, "manifest.json");
                    if (!File.Exists(manifestPath))
                        continue;

                    if (IsOlderHomeDockInstallation(manifestPath, currentVer))
                    {
                        MoveFolderToRecycleBinWithRetry(siblingDir.FullName);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Cleanup] Ошибка при поиске старых версий: {ex.Message}");
            }
        }

        private static bool IsOlderHomeDockInstallation(string manifestPath, Version currentVer)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                JsonElement root = doc.RootElement;

                string name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (!string.Equals(name.Trim(), ServerConfig.AppName, StringComparison.OrdinalIgnoreCase))
                    return false;

                string verStr = root.TryGetProperty("version", out var v) ? v.GetString() ?? "0.0.0" : "0.0.0";
                Version siblingVer = GitHubUpdateService.ParseVersion(verStr);

                return siblingVer < currentVer;
            }
            catch
            {
                return false;
            }
        }

        private static void MoveFolderToRecycleBinWithRetry(string folderPath)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    FileSystem.DeleteDirectory(
                        folderPath,
                        UIOption.OnlyErrorDialogs,
                        RecycleOption.SendToRecycleBin);
                    return;
                }
                catch
                {
                    Thread.Sleep(1000);
                }
            }
        }
    }
}