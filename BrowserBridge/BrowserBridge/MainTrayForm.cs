using System.Diagnostics;
using HomeDockServer.Updater;

namespace HomeDockServer
{
    /// <summary>
    /// Главное окно управления сервером и иконка в системном трее.
    /// </summary>
    public class MainTrayForm : Form
    {
        private readonly SelfUpdateOrchestrator _updateOrchestrator = new();
        private readonly GitHubUpdateService _updateChecker = new();
        private readonly string _serverUrl;

        private NotifyIcon _trayIcon = null!;
        private Label _titleLabel = null!;
        private Label _versionLabel = null!;
        private Label _statusLabel = null!;
        private Button _updateButton = null!;
        private Button _openBrowserButton = null!;
        private bool _allowClose = false;
        private ProgressBar _progressBar = null!;

        public MainTrayForm(string serverUrl)
        {
            _serverUrl = serverUrl;
            InitializeFormStyle();
            InitializeControls();
            InitializeTrayIcon();

            // Сразу прячем окно при старте и запускаем фоновую проверку обновлений
            Load += async (_, _) =>
            {
                Hide();
                await CheckUpdatesSilentlyAsync();
            };
        }

        private void InitializeFormStyle()
        {
            Text = ServerConfig.AppFullTitle;
            Size = new Size(400, 268);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(30, 30, 32);
            ForeColor = Color.White;
            ShowInTaskbar = false;
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        }

        private void InitializeControls()
        {
            _titleLabel = new Label
            {
                Text = $"{ServerConfig.AppAuthor} {ServerConfig.AppName}",
                Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                ForeColor = Color.White,
                Location = new Point(24, 20),
                Size = new Size(340, 30)
            };

            _versionLabel = new Label
            {
                Text = $"Текущая версия: {ServerConfig.AppVersion}",
                Font = new Font("Segoe UI", 10f, FontStyle.Regular),
                ForeColor = Color.FromArgb(180, 180, 185),
                Location = new Point(25, 54),
                Size = new Size(340, 22)
            };

            _statusLabel = new Label
            {
                Text = "Проверка обновлений на GitHub...",
                Font = new Font("Segoe UI", 9f, FontStyle.Italic),
                ForeColor = Color.FromArgb(140, 140, 145),
                Location = new Point(25, 82),
                Size = new Size(340, 22)
            };

            _progressBar = new ProgressBar
            {
                Location = new Point(25, 108),
                Size = new Size(335, 8),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Visible = false
            };

            _updateButton = new Button
            {
                Text = "Обновлений нет",
                Location = new Point(25, 128),
                Size = new Size(335, 38),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                BackColor = Color.FromArgb(65, 65, 70),
                ForeColor = Color.FromArgb(160, 160, 165),
                FlatStyle = FlatStyle.Flat,
                Enabled = false
            };
            _updateButton.FlatAppearance.BorderSize = 0;
            _updateButton.Click += UpdateButton_Click;

            _openBrowserButton = new Button
            {
                Text = "Открыть Home DOCK в браузере",
                Location = new Point(25, 175),
                Size = new Size(335, 32),
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                BackColor = Color.FromArgb(45, 45, 48),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            _openBrowserButton.FlatAppearance.BorderSize = 0;
            _openBrowserButton.Click += (_, _) => OpenBrowser();

            Controls.AddRange(new Control[] { _titleLabel, _versionLabel, _statusLabel, _progressBar, _updateButton, _openBrowserButton });

        }

        private void InitializeTrayIcon()
        {
            var trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Открыть панель управления", null, (_, _) => RestoreWindow());
            trayMenu.Items.Add("Открыть в браузере", null, (_, _) => OpenBrowser());
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Выход", null, (_, _) => ExitApplication());

            _trayIcon = new NotifyIcon
            {
                Icon = Icon,
                Text = ServerConfig.AppFullTitle,
                ContextMenuStrip = trayMenu,
                Visible = true
            };

            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    RestoreWindow();
            };
        }

        private async Task CheckUpdatesSilentlyAsync()
        {
            var result = await _updateChecker.CheckForUpdatesAsync();
            _statusLabel.Text = result.StatusMessage;

            if (result.IsUpdateAvailable)
            {
                _updateButton.Enabled = true;
                _updateButton.Text = $"Обновить до {result.RemoteVersion}";
                _updateButton.BackColor = Color.FromArgb(0, 122, 204); // Активная синяя кнопка
                _updateButton.ForeColor = Color.White;
                _trayIcon.ShowBalloonTip(4000, "Доступно обновление", result.StatusMessage, ToolTipIcon.Info);
            }
            else
            {
                _updateButton.Enabled = false;
                _updateButton.Text = "Установлена последняя версия";
                _updateButton.BackColor = Color.FromArgb(65, 65, 70); // Неактивная серая кнопка
                _updateButton.ForeColor = Color.FromArgb(160, 160, 165);
            }
        }

        private async void UpdateButton_Click(object? sender, EventArgs e)
        {
            _updateButton.Enabled = false;
            _openBrowserButton.Enabled = false;
            _progressBar.Visible = true;
            _progressBar.Value = 0;

            var progress = new Progress<UpdateProgressInfo>(info =>
            {
                _statusLabel.Text = info.Message;
                if (info.IsIndeterminate)
                {
                    _progressBar.Style = ProgressBarStyle.Marquee;
                }
                else
                {
                    _progressBar.Style = ProgressBarStyle.Continuous;
                    _progressBar.Value = Math.Clamp(info.Percentage, 0, 100);
                }
            });

            try
            {
                await _updateOrchestrator.PerformUpdateAndRestartAsync(progress, ExitApplication);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось выполнить обновление:\n{ex.Message}", "Ошибка обновления", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _progressBar.Visible = false;
                _updateButton.Enabled = true;
                _openBrowserButton.Enabled = true;
                _statusLabel.Text = "Сбой при обновлении.";
            }
        }

        private void RestoreWindow()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            _ = CheckUpdatesSilentlyAsync(); // При каждом открытии окна перепроверяем статус
        }

        private void OpenBrowser()
        {
            Process.Start(new ProcessStartInfo($"{_serverUrl}/index.html") { UseShellExecute = true });
        }

        protected override void SetVisibleCore(bool value)
        {
            // Блокируем первый показ окна при запуске приложения, чтобы оно сразу ушло в трей
            if (!IsHandleCreated && value)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // При нажатии на крестик прячем окно в трей, а не закрываем сервер
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        public void ExitApplication()
        {
            _allowClose = true;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            Application.Exit();
        }
    }
}
