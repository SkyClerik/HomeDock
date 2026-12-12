using System.IO;

namespace HomeDockServer
{
    /// <summary>
    /// Сервис фонового обслуживания: очистка корзины и ежедневный бэкап.
    /// </summary>
    public class MaintenanceService
    {
        /// <summary>
        /// Удаляет из корзины вкладки, которые лежат там дольше указанного количества дней.
        /// </summary>
        public void CleanupDeletedTabs(int daysToKeep = 7)
        {
            string trashDir = Path.Combine(ServerConfig.BackupsDir, ServerConfig.DeletedTabsDir);
            if (!Directory.Exists(trashDir))
                return;

            DateTime cutoff = DateTime.Now.AddDays(-daysToKeep);

            foreach (string folderPath in Directory.GetDirectories(trashDir))
            {
                if (Directory.GetLastWriteTime(folderPath) < cutoff)
                {
                    try
                    {
                        Directory.Delete(folderPath, true);
                        Console.WriteLine($"[AutoClean] Удалена старая вкладка: {Path.GetFileName(folderPath)}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[AutoClean] Ошибка удаления {folderPath}: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Создает ежедневную резервную копию всех data.json и settings.json, если сегодня бэкап еще не делался.
        /// </summary>
        public void RunDailyBackup()
        {
            string backupDir = ServerConfig.BackupsDir;
            string markerFile = Path.Combine(backupDir, ".last_backup");
            string todayStr = DateTime.Today.ToString("yyyy-MM-dd");

            if (File.Exists(markerFile) && File.ReadAllText(markerFile).Trim() == todayStr)
                return;

            RecreateBackupDirectory(backupDir);
            int copiedCount = BackupTabsData(backupDir);
            BackupRootSettings(backupDir);

            File.WriteAllText(markerFile, todayStr);
            Console.WriteLine($"[Backup] Резервная копия за {todayStr} создана ({copiedCount} вкладок).");
        }

        /// <summary>
        /// Пересоздает папку бэкапов, сохраняя подпапку deleted_tabs.
        /// </summary>
        private void RecreateBackupDirectory(string backupDir)
        {
            Directory.CreateDirectory(backupDir);
            foreach (string file in Directory.GetFiles(backupDir))
                File.Delete(file);
        }

        /// <summary>
        /// Копирует файлы data.json из всех вкладок в директорию бэкапов.
        /// </summary>
        private int BackupTabsData(string backupDir)
        {
            if (!Directory.Exists(ServerConfig.TabsDir))
                return 0;

            int count = 0;
            foreach (string folderPath in Directory.GetDirectories(ServerConfig.TabsDir).OrderBy(x => x))
            {
                string srcJson = Path.Combine(folderPath, "data.json");
                if (File.Exists(srcJson))
                {
                    string folderName = Path.GetFileName(folderPath);
                    string dstJson = Path.Combine(backupDir, $"{folderName}__data.json");
                    File.Copy(srcJson, dstJson, true);
                    count++;
                }
            }
            return count;
        }

        /// <summary>
        /// Копирует корневой settings.json, если он существует.
        /// </summary>
        private void BackupRootSettings(string backupDir)
        {
            if (File.Exists("settings.json"))
                File.Copy("settings.json", Path.Combine(backupDir, "settings.json"), true);
        }
    }
}
