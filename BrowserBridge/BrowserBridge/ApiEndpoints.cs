using BrowserBridge;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using System.Diagnostics;
using System.IO;

namespace HomeDockServer
{
    /// <summary>
    /// Регистрация всех HTTP API маршрутов приложения.
    /// </summary>
    public static class ApiEndpoints
    {
        public static void MapHomeDockApi(this WebApplication app, MainTrayForm trayForm)
        {
            MapGetEndpoints(app);
            MapPostEndpoints(app, trayForm);
        }

        private static void MapGetEndpoints(WebApplication app)
        {
            // 1. Сканирование вкладок
            app.MapGet("/api/tabs", (TabService tabService) => Results.Ok(tabService.GetTabs()));

            // 2. Случайные обои вкладки
            app.MapGet("/api/tab-wallpaper", (string? dir, TabService tabService) =>
                Results.Ok(new { url = tabService.GetRandomWallpaperUrl(dir) }));

            // 3. Прокси YouTube oEmbed
            app.MapGet("/api/yt-oembed", async (string? url, SystemInteractionService sysService) =>
            {
                if (string.IsNullOrWhiteSpace(url))
                    return Results.BadRequest(new { status = "error", message = "URL не передан" });

                var (success, data, error) = await sysService.GetYoutubeOembedAsync(url);
                return success
                    ? Results.Ok(new { status = "ok", data })
                    : Results.Ok(new { status = "error", message = error });
            });

            // 4. Список шаблонов
            app.MapGet("/api/templates", (TabService tabService) => Results.Ok(tabService.GetTemplates()));

            // 5. Отдача локальной картинки с любого диска ПК
            app.MapGet("/api/local-image", (string? path) =>
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return Results.NotFound("Image not found");

                var provider = new FileExtensionContentTypeProvider();
                if (!provider.TryGetContentType(path, out string? contentType))
                    contentType = "application/octet-stream";

                return Results.File(Path.GetFullPath(path), contentType);
            });

            // 6. Метаданные приложения
            app.MapGet("/api/app-info", () => Results.Ok(new
            {
                author = ServerConfig.AppAuthor,
                name = ServerConfig.AppName,
                version = ServerConfig.AppVersion,
                full_title = ServerConfig.AppNameAndVersion,
                subtitles = ServerConfig.Subtitles
            }));

            // 7. Список открытых вкладок браузеров
            app.MapGet("/api/browser-tabs", async (HttpRequest req, BrowserTabsService browserTabs) =>
            {
                var tabs = await browserTabs.GetOpenBrowserTabsAsync(req.Headers.UserAgent.ToString());
                return Results.Ok(tabs);
            });

            // 8. Характеристики и состояние ПК
            app.MapGet("/api/system-info", (SystemInteractionService sysService) => Results.Ok(sysService.GetDetailedSystemInfo()));

        }

        private static void MapPostEndpoints(WebApplication app, MainTrayForm trayForm)
        {
            // POST-1. Сохранение порядка вкладок
            app.MapPost("/api/save-tabs-order", (SaveTabsOrderRequest req, TabService tabService) =>
            {
                try
                {
                    var renamed = tabService.SaveTabsOrder(req.Tabs);
                    return Results.Ok(new { status = "ok", renamed });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { status = "error", message = ex.Message });
                }
            });

            // POST-2. Удаление вкладки
            app.MapPost("/api/delete-tab", (DeleteTabRequest req, TabService tabService) =>
            {
                try
                {
                    string msg = tabService.DeleteTab(req.Id, req.Mode);
                    return Results.Ok(new { status = "ok", message = msg });
                }
                catch (DirectoryNotFoundException ex)
                {
                    return Results.NotFound(new { status = "error", message = ex.Message });
                }
                catch (Exception ex)
                {
                    return Results.Problem(ex.Message);
                }
            });

            // POST-3. Диалог выбора файла/папки
            app.MapPost("/api/pick-path", (PickPathRequest req, SystemInteractionService sysService) =>
                Results.Ok(new { status = "ok", path = sysService.ShowPickDialog(req.Mode) }));

            // POST-4. Сохранение JSON-данных
            app.MapPost("/api/save-data", (SaveDataRequest req, TabService tabService) =>
            {
                try
                {
                    tabService.SaveJsonData(req.Path, req.Data);
                    return Results.Ok(new { status = "ok", message = "Сохранено" });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { status = "error", message = ex.Message });
                }
            });

            // POST-5. Открытие директории в Проводнике
            app.MapPost("/api/open-dir", (OpenDirRequest req, SystemInteractionService sysService) =>
            {
                var (success, msg) = sysService.OpenDirectory(req.Path);
                return Results.Ok(new { status = success ? "ok" : "error", message = msg });
            });

            // POST-6. Запуск файла на ПК
            app.MapPost("/api/run", (RunAppRequest req, SystemInteractionService sysService) =>
            {
                var (success, msg) = sysService.RunApplication(req);
                return Results.Ok(new { status = success ? "ok" : "error", message = msg });
            });

            // POST-7. Создание новой вкладки из шаблона
            app.MapPost("/api/create-tab", (CreateTabRequest req, TabService tabService) =>
            {
                try
                {
                    string folder = tabService.CreateTabFromTemplate(req);
                    return Results.Ok(new { status = "ok", folder });
                }
                catch (Exception ex)
                {
                    return Results.BadRequest(new { status = "error", message = ex.Message });
                }
            });

            // POST-8. Выключение сервера и закрытие иконки в трее
            app.MapPost("/api/shutdown", () =>
            {
                Task.Run(async () =>
                {
                    await Task.Delay(300);
                    trayForm.Invoke(() => trayForm.ExitApplication());
                });
                return Results.Ok(new { status = "ok" });
            });

            // POST-9. Перезагрузка сервера
            app.MapPost("/api/restart", () =>
            {
                Task.Run(async () =>
                {
                    await Task.Delay(300);
                    string? exePath = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/c timeout /t 2 /nobreak > nul && start \"\" \"{exePath}\" --restarted",
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        Process.Start(psi);
                    }
                    trayForm.Invoke(() => trayForm.ExitApplication());
                });
                return Results.Ok(new { status = "ok" });
            });
        }

    }
}
