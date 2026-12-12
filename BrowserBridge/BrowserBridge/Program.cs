using BrowserBridge;
using HomeDockServer.Updater;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace HomeDockServer
{
    public class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 1. Устанавливаем рабочую папку и читаем manifest.json
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            ServerConfig.LoadFromManifest();
            Directory.CreateDirectory(ServerConfig.TabsDir);
            Directory.CreateDirectory(ServerConfig.TemplatesDir);

            // 2. Убираем соседние старые версии Home DOCK в Корзину Windows
            SelfUpdateOrchestrator.MoveOldVersionsToRecycleBin();

            // 3. Очистка старой корзины вкладок и ежедневный бэкап
            var maintenance = new MaintenanceService();
            maintenance.CleanupDeletedTabs(daysToKeep: 7);
            maintenance.RunDailyBackup();

            // 4. Проверяем, не заблокирована ли текущая версия в manifest.json
            bool isBlocked = string.Equals(ServerConfig.RunStatus, "blocked", StringComparison.OrdinalIgnoreCase);
            string url = $"http://{ServerConfig.Host}:{ServerConfig.Port}";
            var trayForm = new MainTrayForm(url);
            var webApp = BuildWebApplication(args, url, trayForm);

            if (!isBlocked)
            {
                // Запускаем веб-сервер и открываем браузер ТОЛЬКО если статус не blocked
                try
                {
                    webApp.StartAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Не удалось запустить сервер на {url}:\n{ex.Message}", "Ошибка запуска", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                // Открываем браузер только ПОСЛЕ того, как порт 8080 уже слушается
                if (!args.Contains("--restarted"))
                    Process.Start(new ProcessStartInfo($"{url}/index.html") { UseShellExecute = true });
            }
            else
            {
                // Уведомляем пользователя, но НЕ закрываем программу, чтобы работало автообновление из трея
                MessageBox.Show(
                    "Эта версия Home DOCK заблокирована.\nВы можете проверить наличие разблокированного обновления через иконку в системном трее.",
                    "Home DOCK — Запуск ограничен",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );
            }

            // 6. Запускаем WinForms-цикл для работы трея и окна обновлений
            Application.Run(trayForm);

            // Корректно останавливаем веб-сервер при выходе (только если он был запущен)
            if (!isBlocked && webApp != null)
            {
                webApp.StopAsync().GetAwaiter().GetResult();
            }
        }

        private static WebApplication BuildWebApplication(string[] args, string url, MainTrayForm trayForm)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.WebHost.UseUrls(url);
            builder.Services.AddSingleton<TabService>();
            builder.Services.AddSingleton<SystemInteractionService>();
            builder.Services.AddSingleton<BrowserTabsService>();
            builder.Services.ConfigureHttpJsonOptions(opts =>
                opts.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

            var app = builder.Build();

            app.Use(async (context, next) =>
            {
                context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                await next();
            });

            var fileProvider = new PhysicalFileProvider(Directory.GetCurrentDirectory());
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = fileProvider,
                ServeUnknownFileTypes = true
            });

            app.MapHomeDockApi(trayForm);
            return app;
        }

    }
}
