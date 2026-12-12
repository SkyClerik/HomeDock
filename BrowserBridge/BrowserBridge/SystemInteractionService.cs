using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Text.Json;

namespace HomeDockServer
{
    /// <summary>
    /// Сервис системных вызовов ОС: диалоги выбора файлов, запуск приложений, прокси-запросы.
    /// </summary>
    public class SystemInteractionService
    {
        private readonly HttpClient _httpClient = new(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        // Внутри класса SystemInteractionService:
        //private static readonly HashSet<string> SupportedBrowsers = new(StringComparer.OrdinalIgnoreCase)
        //{
        //    "chrome", "msedge", "brave", "opera", "browser", "vivaldi", "firefox"
        //};

        public SystemInteractionService()
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
        }

        /// <summary>
        /// Открывает системный диалог выбора файла или папки в UI-потоке приложения.
        /// </summary>
        public string ShowPickDialog(string mode)
        {
            string result = string.Empty;

            Action showDialogAction = () =>
            {
                using var ownerForm = new Form
                {
                    TopMost = true,
                    StartPosition = FormStartPosition.CenterScreen,
                    Width = 0,
                    Height = 0,
                    FormBorderStyle = FormBorderStyle.None,
                    ShowInTaskbar = false
                };
                ownerForm.Show();
                ownerForm.Hide();

                if (mode == "dir")
                {
                    using var fbd = new FolderBrowserDialog
                    {
                        Description = "Выберите директорию",
                        UseDescriptionForTitle = true
                    };
                    if (fbd.ShowDialog(ownerForm) == DialogResult.OK)
                        result = fbd.SelectedPath;
                }
                else
                {
                    using var ofd = new OpenFileDialog
                    {
                        Title = "Выберите файл",
                        CheckFileExists = true,
                        DereferenceLinks = false,
                        Filter = mode switch
                        {
                            "img" => "Изображения|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.ico;*.svg|Все файлы|*.*",
                            "server" => "Скрипты запуска сервера (*.bat, *.cmd, *.py)|*.bat;*.cmd;*.py|Все файлы|*.*",
                            _ => "Все файлы|*.*"
                        }
                    };
                    if (ofd.ShowDialog(ownerForm) == DialogResult.OK)
                        result = ofd.FileName;
                }
            };

            // Если главное окно WinForms уже создано, выполняем строго в его UI-потоке
            if (Application.OpenForms.Count > 0 && Application.OpenForms.Cast<Form>().FirstOrDefault() is Form mainForm)
            {
                mainForm.Invoke(showDialogAction);
            }
            else
            {
                var staThread = new Thread(() => showDialogAction());
                staThread.SetApartmentState(ApartmentState.STA);
                staThread.Start();
                staThread.Join();
            }

            return string.IsNullOrEmpty(result) ? string.Empty : Path.GetFullPath(result);
        }

        /// <summary>
        /// Открывает указанную папку в файловом менеджере, назначенном в системе по умолчанию (аналог os.startfile).
        /// </summary>
        public (bool Success, string Message) OpenDirectory(string? dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath))
                return (false, "Путь к директории не указан в карточке.");

            if (!Directory.Exists(dirPath))
                return (false, $"Указанная директория не найдена на диске:\n{dirPath}");

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Path.GetFullPath(dirPath),
                    UseShellExecute = true
                };
                Process.Start(psi);
                return (true, "Папка открыта");
            }
            catch (Exception ex)
            {
                return (false, $"Не удалось открыть папку: {ex.Message}");
            }
        }

        /// <summary>
        /// Запускает исполняемый файл или скрипт с поддержкой флага --hidden.
        /// </summary>
        public (bool Success, string Message) RunApplication(RunAppRequest req)
        {
            string appPath = req.Path?.Trim() ?? string.Empty;
            string dirPath = req.Dir?.Trim() ?? string.Empty;
            string appArgs = req.Args?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(appPath))
                return (false, "Путь до файла запуска не указан в карточке.");

            // Если путь не полный (относительный или просто имя файла), ищем в папке bats рядом с BrowserBridge.exe
            if (!Path.IsPathRooted(appPath))
            {
                string batsDir = Path.Combine(AppContext.BaseDirectory, "bats");

                if (Directory.Exists(batsDir))
                {
                    string fileName = Path.GetFileName(appPath);
                    string? foundFile = Directory.EnumerateFiles(batsDir, fileName, SearchOption.AllDirectories)
                                                 .FirstOrDefault();

                    if (!string.IsNullOrEmpty(foundFile))
                    {
                        appPath = foundFile;
                    }
                }
            }

            if (!File.Exists(appPath))
                return (false, $"Файл запуска не найден на диске:\n{appPath}");
            if (!string.IsNullOrEmpty(dirPath) && !Directory.Exists(dirPath))
                return (false, $"Указанная рабочая директория не найдена:\n{dirPath}");

            try
            {
                string workDir = !string.IsNullOrEmpty(dirPath) ? dirPath : Path.GetDirectoryName(appPath)!;
                string ext = Path.GetExtension(appPath).ToLowerInvariant();
                bool isHidden = appArgs.Contains("--hidden", StringComparison.OrdinalIgnoreCase);
                string cleanArgs = appArgs.Replace("--hidden", "", StringComparison.OrdinalIgnoreCase).Trim();

                var psi = new ProcessStartInfo
                {
                    WorkingDirectory = workDir,
                    CreateNoWindow = isHidden,
                    UseShellExecute = !isHidden
                };

                if (ext is ".bat" or ".cmd")
                {
                    psi.FileName = "cmd.exe";
                    psi.Arguments = isHidden
                        ? $"/c \"\"{appPath}\" {cleanArgs}\""
                        : $"/c start \"\" cmd /c \"\"{appPath}\" {cleanArgs}\"";
                }
                else
                {
                    psi.FileName = appPath;
                    psi.Arguments = cleanArgs;
                }

                Process.Start(psi);
                return (true, "Запущено");
            }
            catch (Exception ex)
            {
                return (false, $"Ошибка запуска: {ex.Message}");
            }
        }

        /// <summary>
        /// Проксирует запрос к YouTube oEmbed для обхода CORS в браузере.
        /// </summary>
        public async Task<(bool Success, object? Data, string? Error)> GetYoutubeOembedAsync(string watchUrl)
        {
            string apiUrl = $"https://youtube.com/oembed?url={Uri.EscapeDataString(watchUrl)}&format=json";

            try
            {
                string rawJson = await _httpClient.GetStringAsync(apiUrl);
                var parsed = JsonSerializer.Deserialize<JsonElement>(rawJson);
                return (true, parsed, null);
            }
            catch (Exception ex)
            {
                return (false, null, $"{ex.Message} [URL: {apiUrl}]");
            }
        }



        // Получение информации о системе
        public object GetDetailedSystemInfo()
        {
            var info = new Dictionary<string, object>();

            // 1. ОС и Аптайм
            using (var searcher = new ManagementObjectSearcher("SELECT Caption, Version, OSArchitecture, LastBootUpTime, TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    var bootTime = ManagementDateTimeConverter.ToDateTime(obj["LastBootUpTime"].ToString()!);
                    var uptime = DateTime.Now - bootTime;
                    double totalRamGb = Math.Round(Convert.ToDouble(obj["TotalVisibleMemorySize"]) / (1024 * 1024), 2);
                    double freeRamGb = Math.Round(Convert.ToDouble(obj["FreePhysicalMemory"]) / (1024 * 1024), 2);

                    info["os"] = new
                    {
                        name = obj["Caption"]?.ToString()?.Trim(),
                        version = obj["Version"]?.ToString(),
                        arch = obj["OSArchitecture"]?.ToString(),
                        uptime = $"{uptime.Days}д {uptime.Hours}ч {uptime.Minutes}м",
                        totalRamGb,
                        usedRamGb = Math.Round(totalRamGb - freeRamGb, 2),
                        ramLoadPercent = Math.Round(((totalRamGb - freeRamGb) / totalRamGb) * 100, 1)
                    };
                }
            }

            // 2. Процессор и текущая нагрузка
            using (var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, LoadPercentage FROM Win32_Processor"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    info["cpu"] = new
                    {
                        name = obj["Name"]?.ToString()?.Trim(),
                        cores = obj["NumberOfCores"],
                        threads = obj["NumberOfLogicalProcessors"],
                        maxClockMhz = obj["MaxClockSpeed"],
                        loadPercent = obj["LoadPercentage"] ?? 0
                    };
                }
            }

            // 3. Видеокарты и версии драйверов
            var gpus = new List<object>();
            using (var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, DriverDate, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    double vramGb = obj["AdapterRAM"] != null ? Math.Round(Convert.ToDouble(obj["AdapterRAM"]) / (1024 * 1024 * 1024), 2) : 0;
                    string rawDate = obj["DriverDate"]?.ToString() ?? "";
                    string driverDate = rawDate.Length >= 8 ? $"{rawDate[6..8]}.{rawDate[4..6]}.{rawDate[0..4]}" : "Н/Д";

                    gpus.Add(new
                    {
                        name = obj["Name"]?.ToString(),
                        driverVersion = obj["DriverVersion"]?.ToString(),
                        driverDate,
                        vramGb,
                        resolution = $"{obj["CurrentHorizontalResolution"]}x{obj["CurrentVerticalResolution"]} @ {obj["CurrentRefreshRate"]}Hz"
                    });
                }
            }
            info["gpus"] = gpus;

            // 4. Материнская плата и BIOS
            using (var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    info["motherboard"] = $"{obj["Manufacturer"]} {obj["Product"]}";
                }
            }

            // 5. Физические и логические диски
            var drives = new List<object>();
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
            {
                double totalGb = Math.Round(d.TotalSize / (1024.0 * 1024 * 1024), 1);
                double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024 * 1024), 1);
                drives.Add(new
                {
                    name = d.Name,
                    label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Локальный диск" : d.VolumeLabel,
                    format = d.DriveFormat,
                    type = d.DriveType.ToString(),
                    totalGb,
                    freeGb,
                    usedPercent = Math.Round(((totalGb - freeGb) / totalGb) * 100, 1)
                });
            }
            info["drives"] = drives;

            // 6. Оценка производительности Windows (WinSAT)
            using (var searcher = new ManagementObjectSearcher("SELECT CPUScore, MemoryScore, GraphicsScore, D3DScore, DiskScore, WinSPRLevel FROM Win32_WinSAT"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    info["winsat"] = new
                    {
                        baseScore = obj["WinSPRLevel"],
                        cpu = obj["CPUScore"],
                        memory = obj["MemoryScore"],
                        graphics = obj["GraphicsScore"],
                        gamingGraphics = obj["D3DScore"],
                        disk = obj["DiskScore"]
                    };
                }
            }

            // 7. Проблемные устройства / драйверы (где статус != OK)
            var problemDevices = new List<object>();
            using (var searcher = new ManagementObjectSearcher("SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    problemDevices.Add(new
                    {
                        name = obj["Name"]?.ToString(),
                        errorCode = obj["ConfigManagerErrorCode"]
                    });
                }
            }
            info["problemDevices"] = problemDevices;

            return info;
        }
    }
}