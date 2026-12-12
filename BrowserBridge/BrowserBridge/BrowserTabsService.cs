using HomeDockServer;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace BrowserBridge;

public sealed class BrowserTabsService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(1) };

    // Кэш собранных вкладок для Opera после перезапуска
    private static readonly object _cacheLock = new();
    private static List<BrowserTabInfo>? _cachedOperaTabs;
    private static bool _isOperaCaptureRunning;

    [DllImport("ntdll.dll")]
    private static extern uint RtlDecompressBuffer(
        ushort CompressionFormat,
        byte[] UncompressedBuffer,
        int UncompressedBufferSize,
        byte[] CompressedBuffer,
        int CompressedBufferSize,
        out int FinalUncompressedSize);

    public async Task<List<BrowserTabInfo>> GetOpenBrowserTabsAsync(string? userAgent = null)
    {
        var result = new List<BrowserTabInfo>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddTab(string? title, string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            url = url.Trim();

            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return;

            if (url.Contains("127.0.0.1:8080") || url.Contains("localhost:8080"))
                return;

            if (seenUrls.Add(url))
            {
                string cleanTitle = string.IsNullOrWhiteSpace(title) ? url : title.Trim();
                result.Add(new BrowserTabInfo(cleanTitle, url));
            }
        }

        string ua = userAgent ?? "";
        bool isOpera = ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Opera", StringComparison.OrdinalIgnoreCase);
        bool isYandex = ua.Contains("YaBrowser", StringComparison.OrdinalIgnoreCase);
        bool isFirefox = ua.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
        bool isEdge = ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase);

        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // 1. Opera / Opera GX
        if (isOpera)
        {
            // Проверяем, не лежат ли в кэше уже собранные после перезапуска вкладки
            lock (_cacheLock)
            {
                if (_cachedOperaTabs != null)
                {
                    foreach (var t in _cachedOperaTabs) AddTab(t.Title, t.Url);
                    _cachedOperaTabs = null;
                    return result;
                }

                // Если сбор уже идет в фоне, просто ждем
                if (_isOperaCaptureRunning)
                    return result;
            }

            if (Process.GetProcessesByName("opera").Length > 0)
            {
                lock (_cacheLock) { _isOperaCaptureRunning = true; }

                // Запускаем в независимом фоновом потоке, чтобы закрытие браузера не оборвало задачу
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var captured = await CaptureOperaTabsViaCdpAsync(roamApp);
                        lock (_cacheLock)
                        {
                            _cachedOperaTabs = captured;
                        }
                    }
                    finally
                    {
                        lock (_cacheLock) { _isOperaCaptureRunning = false; }
                    }
                });
            }
            return result;
        }

        // 2. Яндекс Браузер
        if (isYandex && Process.GetProcessesByName("browser").Length > 0)
        {
            ReadLatestChromiumTabs(Path.Combine(localApp, "Yandex", "YandexBrowser", "User Data"), AddTab);
            return result;
        }

        // 3. Microsoft Edge
        if (isEdge && Process.GetProcessesByName("msedge").Length > 0)
        {
            ReadLatestChromiumTabs(Path.Combine(localApp, "Microsoft", "Edge", "User Data"), AddTab);
            return result;
        }

        // 4. Mozilla Firefox
        if (isFirefox && Process.GetProcessesByName("firefox").Length > 0)
        {
            string ffProfiles = Path.Combine(roamApp, "Mozilla", "Firefox", "Profiles");
            if (Directory.Exists(ffProfiles))
            {
                try
                {
                    var latestFf = Directory.EnumerateFiles(ffProfiles, "recovery.jsonlz4", SearchOption.AllDirectories)
                        .Select(f => new FileInfo(f))
                        .Where(fi => fi.Length > 12)
                        .OrderByDescending(fi => fi.LastWriteTimeUtc)
                        .FirstOrDefault();

                    if (latestFf != null)
                    {
                        foreach (var tab in ParseFirefoxJsonLz4(latestFf.FullName))
                            AddTab(tab.Title, tab.Url);
                    }
                }
                catch { }
            }
            return result;
        }

        // 5. Google Chrome / Brave / Vivaldi
        if (Process.GetProcessesByName("chrome").Length > 0)
            ReadLatestChromiumTabs(Path.Combine(localApp, "Google", "Chrome", "User Data"), AddTab);
        if (Process.GetProcessesByName("brave").Length > 0)
            ReadLatestChromiumTabs(Path.Combine(localApp, "BraveSoftware", "Brave-Browser", "User Data"), AddTab);
        if (Process.GetProcessesByName("vivaldi").Length > 0)
            ReadLatestChromiumTabs(Path.Combine(localApp, "Vivaldi", "User Data"), AddTab);

        return result;
    }

    private static async Task<List<BrowserTabInfo>> CaptureOperaTabsViaCdpAsync(string roamApp)
    {
        var captured = new List<BrowserTabInfo>();
        string? operaExe = null;

        foreach (var p in Process.GetProcessesByName("opera"))
        {
            try
            {
                string? path = p.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    // Если это внутренний exe из папки версии (например ...\Opera GX\128.0.1.2\opera.exe), берем корневой лаунчер
                    string? parentDir = Directory.GetParent(Path.GetDirectoryName(path)!)?.FullName;
                    string? rootLauncher = parentDir != null ? Path.Combine(parentDir, "opera.exe") : null;
                    operaExe = (!string.IsNullOrEmpty(rootLauncher) && File.Exists(rootLauncher)) ? rootLauncher : path;
                    break;
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(operaExe))
            return captured;

        string userDataDir = operaExe.Contains("Opera GX", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(roamApp, "Opera Software", "Opera GX Stable")
            : Path.Combine(roamApp, "Opera Software", "Opera Stable");

        string tempDebugDir = Path.Combine(Path.GetTempPath(), "HomeDock_OperaDebug");

        await Task.Delay(400);

        // 1. Мягко закрываем Opera, чтобы она сбросила свежую сессию на диск
        await CloseProcessesGracefullyAsync("opera");

        // 2. Копируем сессию во временный профиль (Chromium блокирует порт 9222 на основном профиле)
        CopyOperaSessionFiles(userDataDir, tempDebugDir);

        // 3. Запускаем дебаг-Opera на временном профиле
        Process.Start(new ProcessStartInfo
        {
            FileName = operaExe,
            WorkingDirectory = Path.GetDirectoryName(operaExe),
            Arguments = $"--remote-debugging-port=9222 --remote-allow-origins=* --user-data-dir=\"{tempDebugDir}\" --restore-last-session --no-first-run --no-default-browser-check",
            UseShellExecute = true
        });

        // 4. Опрашиваем 127.0.0.1:9222/json (до 10 секунд)
        string cdpEndpoint = "http://" + "127.0.0.1:9222/json";
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(500);
            try
            {
                string json = await Http.GetStringAsync(cdpEndpoint);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    string? type = el.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                    string? url = el.TryGetProperty("url", out var up) ? up.GetString() : null;
                    string? title = el.TryGetProperty("title", out var tlp) ? tlp.GetString() : url;

                    if (type == "page" && !string.IsNullOrEmpty(url))
                    {
                        captured.Add(new BrowserTabInfo(title ?? url, url));
                    }
                }
                if (captured.Count > 0) break;
            }
            catch { }
        }

        // 5. Закрываем отладочную Opera, чистим временную папку и запускаем обычную Opera
        await CloseProcessesGracefullyAsync("opera");
        try { if (Directory.Exists(tempDebugDir)) Directory.Delete(tempDebugDir, true); } catch { }

        Process.Start(new ProcessStartInfo
        {
            FileName = operaExe,
            WorkingDirectory = Path.GetDirectoryName(operaExe),
            Arguments = "--restore-last-session",
            UseShellExecute = true
        });

        return captured;
    }

    private static void CopyOperaSessionFiles(string sourceDir, string targetDir)
    {
        try
        {
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
            Directory.CreateDirectory(targetDir);

            foreach (string fileName in new[] { "Local State", "Preferences" })
            {
                string srcFile = Path.Combine(sourceDir, fileName);
                if (File.Exists(srcFile))
                    File.Copy(srcFile, Path.Combine(targetDir, fileName), true);
            }

            // Копируем папку Sessions (может лежать в корне профиля или в Default)
            foreach (string sub in new[] { "", "Default" })
            {
                string srcSessions = string.IsNullOrEmpty(sub)
                    ? Path.Combine(sourceDir, "Sessions")
                    : Path.Combine(sourceDir, sub, "Sessions");

                if (Directory.Exists(srcSessions))
                {
                    string dstSessions = string.IsNullOrEmpty(sub)
                        ? Path.Combine(targetDir, "Sessions")
                        : Path.Combine(targetDir, sub, "Sessions");
                    Directory.CreateDirectory(dstSessions);

                    foreach (string file in Directory.GetFiles(srcSessions))
                        File.Copy(file, Path.Combine(dstSessions, Path.GetFileName(file)), true);
                }

                string srcPrefs = Path.Combine(sourceDir, "Default", "Preferences");
                if (sub == "Default" && File.Exists(srcPrefs))
                {
                    Directory.CreateDirectory(Path.Combine(targetDir, "Default"));
                    File.Copy(srcPrefs, Path.Combine(targetDir, "Default", "Preferences"), true);
                }
            }
        }
        catch { }
    }

    private static async Task CloseProcessesGracefullyAsync(string processName)
    {
        var procs = Process.GetProcessesByName(processName);
        foreach (var p in procs)
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
        }

        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(250);
            if (Process.GetProcessesByName(processName).Length == 0) return;
        }

        foreach (var p in Process.GetProcessesByName(processName))
        {
            try { p.Kill(); } catch { }
        }
        await Task.Delay(400);
    }

    private static void ReadLatestChromiumTabs(string baseDir, Action<string?, string?> addTab)
    {
        if (!Directory.Exists(baseDir)) return;
        try
        {
            var latestTabsFile = Directory.EnumerateFiles(baseDir, "Tabs_*", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Where(fi => fi.Length > 0)
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .FirstOrDefault();

            if (latestTabsFile != null)
            {
                foreach (var tab in ParseChromiumTabsFile(latestTabsFile.FullName))
                    addTab(tab.Title, tab.Url);
            }
        }
        catch { }
    }
    private static List<BrowserTabInfo> ParseChromiumTabsFile(string path)
    {
        byte[] data;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            data = new byte[fs.Length];
            int totalRead = 0;
            while (totalRead < data.Length)
            {
                int r = fs.Read(data, totalRead, data.Length - totalRead);
                if (r == 0) break;
                totalRead += r;
            }
        }
        var tabsById = new Dictionary<int, (int Index, BrowserTabInfo Info)>();
        var validTabIds = new HashSet<int>();
        if (data.Length < 12 || data[0] != 'S' || data[1] != 'N' || data[2] != 'S' || data[3] != 'S')
            return new List<BrowserTabInfo>();
        int pos = 8;
        while (pos + 3 <= data.Length)
        {
            ushort cmdSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
            pos += 2;
            if (cmdSize == 0 || pos + cmdSize > data.Length) break;
            byte cmdId = data[pos];
            var payload = data.AsSpan(pos + 1, cmdSize - 1);
            pos += cmdSize;
            if (cmdId == 0 && payload.Length >= 8)
            {
                int tabId = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4));
                validTabIds.Add(tabId);
            }
            else if ((cmdId == 1 || cmdId == 6) && payload.Length > 16)
            {
                try
                {
                    int p = 4;
                    if (p + 12 > payload.Length) continue;
                    int tabId = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(p, 4));
                    int navIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(p + 4, 4));
                    int urlLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(p + 8, 4));
                    p += 12;
                    if (urlLen <= 0 || urlLen > 4096 || p + urlLen > payload.Length) continue;
                    string url = Encoding.UTF8.GetString(payload.Slice(p, urlLen));
                    int alignedUrlLen = (urlLen + 3) & ~3;
                    p += alignedUrlLen;
                    string title = url;
                    if (p + 4 <= payload.Length)
                    {
                        int titleCharLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(p, 4));
                        p += 4;
                        int titleByteLen = titleCharLen * 2;
                        if (titleCharLen > 0 && titleCharLen < 1024 && p + titleByteLen <= payload.Length)
                        {
                            title = Encoding.Unicode.GetString(payload.Slice(p, titleByteLen));
                        }
                    }
                    if (url.StartsWith("http://") || url.StartsWith("https://"))
                    {
                        if (!tabsById.TryGetValue(tabId, out var existing) || navIndex >= existing.Index)
                        {
                            tabsById[tabId] = (navIndex, new BrowserTabInfo(title, url));
                        }
                    }
                }
                catch { }
            }
            else if ((cmdId == 2 || cmdId == 9) && payload.Length >= 4)
            {
                int closedTabId = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4));
                tabsById.Remove(closedTabId);
                validTabIds.Remove(closedTabId);
            }
        }
        return tabsById
        .Where(kv => validTabIds.Count == 0 || validTabIds.Contains(kv.Key))
        .Select(kv => kv.Value.Info)
        .ToList();
    }
    private static List<BrowserTabInfo> ParseFirefoxJsonLz4(string path)
    {
        var list = new List<BrowserTabInfo>();
        byte[] fileBytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            fileBytes = new byte[fs.Length];
            fs.ReadExactly(fileBytes);
        }
        if (fileBytes.Length < 12 || Encoding.ASCII.GetString(fileBytes, 0, 7) != "mozLz40")
            return list;
        int uncompSize = BinaryPrimitives.ReadInt32LittleEndian(fileBytes.AsSpan(8, 4));
        if (uncompSize <= 0 || uncompSize > 50_000_000) return list;
        byte[] compressed = fileBytes.AsSpan(12).ToArray();
        byte[] uncompressed = new byte[uncompSize];
        uint status = RtlDecompressBuffer(0x0104, uncompressed, uncompSize, compressed, compressed.Length, out int finalSize);
        if (status != 0 || finalSize <= 0) return list;
        using var doc = JsonDocument.Parse(uncompressed.AsMemory(0, finalSize));
        if (doc.RootElement.TryGetProperty("windows", out var windows))
        {
            foreach (var win in windows.EnumerateArray())
            {
                if (!win.TryGetProperty("tabs", out var tabs)) continue;
                foreach (var tab in tabs.EnumerateArray())
                {
                    if (!tab.TryGetProperty("entries", out var entries)) continue;
                    int idx = tab.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : entries.GetArrayLength();
                    if (entries.GetArrayLength() == 0) continue;
                    int entryIdx = Math.Clamp(idx - 1, 0, entries.GetArrayLength() - 1);
                    var entry = entries[entryIdx];
                    string? url = entry.TryGetProperty("url", out var u) ? u.GetString() : null;
                    string? title = entry.TryGetProperty("title", out var t) ? t.GetString() : url;
                    if (!string.IsNullOrEmpty(url))
                        list.Add(new BrowserTabInfo(title ?? url, url));
                }
            }
        }
        return list;
    }
}