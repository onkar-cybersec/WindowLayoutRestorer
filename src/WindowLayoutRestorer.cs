using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Window Layout Restorer")]
[assembly: System.Reflection.AssemblyProduct("Window Layout Restorer")]
[assembly: System.Reflection.AssemblyDescription("Restores desktop window layouts after sleep or monitor reconnects.")]

namespace WindowLayoutRestorer
{
    internal static class Program
    {
        private static Mutex singleInstanceMutex;

        [STAThread]
        private static void Main(string[] args)
        {
            LaunchOptions launchOptions = LaunchOptions.Parse(args);
            if (launchOptions.OpenSettingsOnly)
            {
                ShowSettingsDialog();
                return;
            }

            bool createdNew;
            singleInstanceMutex = new Mutex(true, "WindowLayoutRestorer.SingleInstance", out createdNew);
            if (!createdNew)
            {
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new TrayApplicationContext(launchOptions));
            }
            finally
            {
                singleInstanceMutex.ReleaseMutex();
            }
        }

        private static void ShowSettingsDialog()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Logger logger = new Logger();
            SettingsRepository settingsRepository = new SettingsRepository(logger);
            AppSettings settings = settingsRepository.Load();

            using (SettingsForm form = new SettingsForm(settings, AppPaths.AppDataDirectory, logger.LogPath))
            {
                if (form.ShowDialog() == DialogResult.OK)
                {
                    settingsRepository.Save(form.Settings);
                    StartupManager.Apply(form.Settings, logger);
                    logger.Info("Settings saved from command-line settings window.");
                }
            }
        }
    }

    internal sealed class LaunchOptions
    {
        public bool ForceTrayIcon { get; private set; }
        public bool OpenSettingsOnly { get; private set; }

        public static LaunchOptions Parse(string[] args)
        {
            LaunchOptions options = new LaunchOptions();
            foreach (string rawArg in args ?? new string[0])
            {
                string arg = (rawArg ?? "").Trim().ToLowerInvariant();
                if (arg == "--show-tray" || arg == "/show-tray")
                {
                    options.ForceTrayIcon = true;
                }
                else if (arg == "--settings" || arg == "/settings")
                {
                    options.OpenSettingsOnly = true;
                }
            }

            return options;
        }
    }

    internal static class AppPaths
    {
        public const string AppName = "Window Layout Restorer";
        public const string AppDataFolderName = "WindowLayoutRestorer";

        public static string AppDataDirectory
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppDataFolderName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string LayoutPath
        {
            get { return Path.Combine(AppDataDirectory, "layout.json"); }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(AppDataDirectory, "settings.json"); }
        }

        public static string LogPath
        {
            get { return Path.Combine(AppDataDirectory, "WindowLayoutRestorer.log"); }
        }
    }

    public sealed class AppSettings
    {
        public AppSettings()
        {
            StartWithWindows = true;
            RestoreAfterWake = true;
            RestoreDelaySeconds = 8;
            RestoreRetryAttempts = 12;
            RestoreRetryIntervalSeconds = 5;
            ShowTrayIcon = false;
            ShowNotifications = false;
        }

        public bool StartWithWindows { get; set; }
        public bool RestoreAfterWake { get; set; }
        public int RestoreDelaySeconds { get; set; }
        public int RestoreRetryAttempts { get; set; }
        public int RestoreRetryIntervalSeconds { get; set; }
        public bool ShowTrayIcon { get; set; }
        public bool ShowNotifications { get; set; }

        public AppSettings Clone()
        {
            return new AppSettings
            {
                StartWithWindows = StartWithWindows,
                RestoreAfterWake = RestoreAfterWake,
                RestoreDelaySeconds = RestoreDelaySeconds,
                RestoreRetryAttempts = RestoreRetryAttempts,
                RestoreRetryIntervalSeconds = RestoreRetryIntervalSeconds,
                ShowTrayIcon = ShowTrayIcon,
                ShowNotifications = ShowNotifications
            };
        }

        public void Normalize()
        {
            RestoreDelaySeconds = Clamp(RestoreDelaySeconds, 5, 30);
            RestoreRetryAttempts = Clamp(RestoreRetryAttempts, 1, 12);
            RestoreRetryIntervalSeconds = 5;
            if (!ShowTrayIcon)
            {
                ShowNotifications = false;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }

            if (value > max)
            {
                return max;
            }

            return value;
        }
    }

    internal sealed class SettingsRepository
    {
        private readonly Logger logger;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();

        public SettingsRepository(Logger logger)
        {
            this.logger = logger;
        }

        public AppSettings Load()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsPath))
                {
                    AppSettings settings = serializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsPath));
                    if (settings != null)
                    {
                        settings.Normalize();
                        return settings;
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error("Could not read settings. Defaults will be used.", ex);
            }

            AppSettings defaults = new AppSettings();
            Save(defaults);
            return defaults;
        }

        public void Save(AppSettings settings)
        {
            settings.Normalize();
            File.WriteAllText(AppPaths.SettingsPath, serializer.Serialize(settings));
        }
    }

    internal sealed class Logger
    {
        private readonly object syncRoot = new object();

        public string LogPath
        {
            get { return AppPaths.LogPath; }
        }

        public Logger()
        {
            TryRotate();
        }

        public void Info(string message)
        {
            Write("INFO", message, null);
        }

        public void Error(string message, Exception ex)
        {
            Write("ERROR", message, ex);
        }

        private void Write(string level, string message, Exception ex)
        {
            try
            {
                lock (syncRoot)
                {
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + message;
                    if (ex != null)
                    {
                        line += " " + ex.GetType().Name + ": " + ex.Message;
                    }

                    File.AppendAllText(LogPath, line + Environment.NewLine);
                }
            }
            catch
            {
                // Logging must never interrupt window restoration.
            }
        }

        private void TryRotate()
        {
            try
            {
                FileInfo info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 1024 * 1024)
                {
                    string oldPath = Path.Combine(AppPaths.AppDataDirectory, "WindowLayoutRestorer.old.log");
                    if (File.Exists(oldPath))
                    {
                        File.Delete(oldPath);
                    }

                    File.Move(LogPath, oldPath);
                }
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    internal static class StartupManager
    {
        private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "Window Layout Restorer";

        public static void Apply(AppSettings settings, Logger logger)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunSubKey))
                {
                    if (key == null)
                    {
                        logger.Info("Startup registry key could not be opened.");
                        return;
                    }

                    object existing = key.GetValue(RunValueName);
                    if (settings.StartWithWindows)
                    {
                        string command = "\"" + Application.ExecutablePath + "\" --background";
                        if (!string.Equals(existing as string, command, StringComparison.OrdinalIgnoreCase))
                        {
                            key.SetValue(RunValueName, command, RegistryValueKind.String);
                            logger.Info("Startup enabled in HKCU Run key.");
                        }
                    }
                    else if (existing != null)
                    {
                        key.DeleteValue(RunValueName, false);
                        logger.Info("Startup disabled in HKCU Run key.");
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error("Could not update startup registry setting.", ex);
            }
        }
    }

    internal sealed class TrayApplicationContext : ApplicationContext
    {
        private NotifyIcon notifyIcon;
        private readonly Logger logger;
        private readonly SettingsRepository settingsRepository;
        private readonly LayoutService layoutService;
        private readonly System.Windows.Forms.Timer restoreTimer;
        private AppSettings settings;
        private bool trayIconVisible;
        private int restoreAttemptsRemaining;
        private bool restorePending;
        private DateTime restoreRetryDeadlineUtc;

        public TrayApplicationContext(LaunchOptions launchOptions)
        {
            logger = new Logger();
            logger.Info("Application startup. EXE path: " + Application.ExecutablePath);

            settingsRepository = new SettingsRepository(logger);
            settings = settingsRepository.Load();
            StartupManager.Apply(settings, logger);

            layoutService = new LayoutService(logger);
            restoreTimer = new System.Windows.Forms.Timer();
            restoreTimer.Interval = Math.Max(1, settings.RestoreRetryIntervalSeconds) * 1000;
            restoreTimer.Tick += RestoreTimerOnTick;

            trayIconVisible = settings.ShowTrayIcon || (launchOptions != null && launchOptions.ForceTrayIcon);
            if (trayIconVisible)
            {
                CreateTrayIcon();
            }
            else
            {
                logger.Info("Running in hidden background mode. No system tray icon will be shown.");
            }

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

            LogCurrentMonitors("startup");
        }

        private void CreateTrayIcon()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Save Layout", null, delegate { SaveLayout(true); });
            menu.Items.Add("Restore Layout", null, delegate { QueueRestore(1, true); });
            menu.Items.Add("Open Settings", null, delegate { OpenSettings(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });

            notifyIcon = new NotifyIcon();
            notifyIcon.Icon = SystemIcons.Application;
            notifyIcon.Text = AppPaths.AppName;
            notifyIcon.ContextMenuStrip = menu;
            notifyIcon.Visible = true;
            notifyIcon.DoubleClick += delegate { QueueRestore(1, true); };
        }

        private void SaveLayout(bool showMessage)
        {
            try
            {
                int count = layoutService.SaveLayout();
                logger.Info("Layout saved. Windows saved: " + count);
                if (showMessage && settings.ShowNotifications)
                {
                    ShowNotification("Layout saved", count + " windows saved.", ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                logger.Error("Save layout failed.", ex);
                if (settings.ShowNotifications)
                {
                    ShowNotification("Save failed", ex.Message, ToolTipIcon.Error);
                }
            }
        }

        private void QueueRestore(int initialDelaySeconds, bool showMessage)
        {
            restorePending = true;
            restoreAttemptsRemaining = settings.RestoreRetryAttempts;
            restoreRetryDeadlineUtc = DateTime.UtcNow.AddSeconds(Math.Max(1, initialDelaySeconds) + (settings.RestoreRetryAttempts * settings.RestoreRetryIntervalSeconds));
            ScheduleRestoreAttempt(initialDelaySeconds);
            logger.Info("Restore queued. Delay seconds: " + initialDelaySeconds + ", retry interval seconds: " + settings.RestoreRetryIntervalSeconds + ", max attempts: " + restoreAttemptsRemaining);

            if (showMessage && settings.ShowNotifications)
            {
                ShowNotification("Restore queued", "Waiting for monitors to reconnect, then restoring windows.", ToolTipIcon.Info);
            }
        }

        private void ScheduleRestoreAttempt(int delaySeconds)
        {
            restoreTimer.Stop();
            restoreTimer.Interval = Math.Max(1, delaySeconds) * 1000;
            restoreTimer.Start();
        }

        private void RestoreTimerOnTick(object sender, EventArgs e)
        {
            if (!restorePending)
            {
                restoreTimer.Stop();
                return;
            }

            restoreTimer.Interval = Math.Max(1, settings.RestoreRetryIntervalSeconds) * 1000;

            if (restoreAttemptsRemaining <= 0 || DateTime.UtcNow > restoreRetryDeadlineUtc)
            {
                restorePending = false;
                restoreTimer.Stop();
                logger.Info("Restore stopped because the 60-second retry window ended.");
                return;
            }

            try
            {
                RestoreResult result = layoutService.RestoreLayout();
                restoreAttemptsRemaining--;
                if (result.PendingWindows == 0 || restoreAttemptsRemaining <= 0 || DateTime.UtcNow > restoreRetryDeadlineUtc)
                {
                    restorePending = false;
                    restoreTimer.Stop();
                    logger.Info("Restore complete. Restored: " + result.RestoredWindows + ", pending: " + result.PendingWindows + ", topology ready: " + result.TopologyReady);
                    if (settings.ShowNotifications)
                    {
                        ShowNotification(
                            3000,
                            "Restore complete",
                            result.RestoredWindows + " restored, " + result.PendingWindows + " pending.",
                            result.PendingWindows == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
                    }
                }
                else
                {
                    logger.Info("Restore attempt finished. Restored: " + result.RestoredWindows + ", pending: " + result.PendingWindows + ", topology ready: " + result.TopologyReady + ", attempts left: " + restoreAttemptsRemaining);
                }
            }
            catch (Exception ex)
            {
                restorePending = false;
                restoreTimer.Stop();
                logger.Error("Restore failed.", ex);
                if (settings.ShowNotifications)
                {
                    ShowNotification("Restore failed", ex.Message, ToolTipIcon.Error);
                }
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                logger.Info("Sleep or hibernate detected.");
                SaveLayout(false);
            }
            else if (e.Mode == PowerModes.Resume)
            {
                logger.Info("Wake/resume detected.");
                if (settings.RestoreAfterWake)
                {
                    QueueRestore(settings.RestoreDelaySeconds, false);
                }
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            logger.Info("Monitor reconnect or display settings change detected.");
            LogCurrentMonitors("display change");
            if (restorePending)
            {
                ScheduleRestoreAttempt(1);
                logger.Info("Pending restore moved earlier after display change without resetting the retry window.");
            }
        }

        private void OpenSettings()
        {
            try
            {
                using (SettingsForm form = new SettingsForm(settings, AppPaths.AppDataDirectory, logger.LogPath))
                {
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        settings = form.Settings;
                        settingsRepository.Save(settings);
                        StartupManager.Apply(settings, logger);
                        logger.Info("Settings saved.");
                        if (settings.ShowNotifications)
                        {
                            ShowNotification("Settings saved", "Window Layout Restorer settings were updated.", ToolTipIcon.Info);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error("Could not open or save settings.", ex);
                if (settings.ShowNotifications)
                {
                    ShowNotification("Settings failed", ex.Message, ToolTipIcon.Error);
                }
            }
        }

        private void ShowNotification(string title, string text, ToolTipIcon icon)
        {
            ShowNotification(3000, title, text, icon);
        }

        private void ShowNotification(int timeout, string title, string text, ToolTipIcon icon)
        {
            if (notifyIcon != null && notifyIcon.Visible)
            {
                notifyIcon.ShowBalloonTip(timeout, title, text, icon);
            }
        }

        private void LogCurrentMonitors(string reason)
        {
            try
            {
                foreach (MonitorInfoModel monitor in MonitorService.GetMonitors())
                {
                    logger.Info("Monitor detected (" + reason + "): #" + monitor.Index + " " + monitor.DeviceName + " " + monitor.FriendlyName + " " + monitor.DeviceId + " " + monitor.X + "," + monitor.Y + " " + monitor.Width + "x" + monitor.Height + (monitor.Primary ? " primary" : ""));
                }
            }
            catch (Exception ex)
            {
                logger.Error("Could not log monitor list.", ex);
            }
        }

        protected override void ExitThreadCore()
        {
            logger.Info("Application exit requested.");
            restoreTimer.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (notifyIcon != null)
            {
                notifyIcon.Visible = false;
                notifyIcon.Dispose();
            }
            base.ExitThreadCore();
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly CheckBox startWithWindowsCheckBox;
        private readonly CheckBox restoreAfterWakeCheckBox;
        private readonly CheckBox showTrayIconCheckBox;
        private readonly CheckBox notificationsCheckBox;
        private readonly NumericUpDown delayNumeric;
        private readonly NumericUpDown retryAttemptsNumeric;
        private readonly NumericUpDown retryIntervalNumeric;
        private readonly string settingsFolder;

        public SettingsForm(AppSettings currentSettings, string settingsFolder, string logPath)
        {
            Settings = currentSettings.Clone();
            this.settingsFolder = settingsFolder;

            Text = AppPaths.AppName + " Settings";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 360);

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(14);
            layout.ColumnCount = 2;
            layout.RowCount = 10;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            for (int i = 0; i < 8; i++)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(layout);

            Label title = new Label();
            title.Text = AppPaths.AppName;
            title.Font = new Font(Font, FontStyle.Bold);
            title.AutoSize = true;
            layout.Controls.Add(title, 0, 0);
            layout.SetColumnSpan(title, 2);

            startWithWindowsCheckBox = new CheckBox();
            startWithWindowsCheckBox.Text = "Start automatically when Windows starts";
            startWithWindowsCheckBox.Checked = Settings.StartWithWindows;
            startWithWindowsCheckBox.AutoSize = true;
            layout.Controls.Add(startWithWindowsCheckBox, 0, 1);
            layout.SetColumnSpan(startWithWindowsCheckBox, 2);

            restoreAfterWakeCheckBox = new CheckBox();
            restoreAfterWakeCheckBox.Text = "Restore windows automatically after wake";
            restoreAfterWakeCheckBox.Checked = Settings.RestoreAfterWake;
            restoreAfterWakeCheckBox.AutoSize = true;
            layout.Controls.Add(restoreAfterWakeCheckBox, 0, 2);
            layout.SetColumnSpan(restoreAfterWakeCheckBox, 2);

            showTrayIconCheckBox = new CheckBox();
            showTrayIconCheckBox.Text = "Show system tray icon";
            showTrayIconCheckBox.Checked = Settings.ShowTrayIcon;
            showTrayIconCheckBox.AutoSize = true;
            showTrayIconCheckBox.CheckedChanged += delegate
            {
                if (notificationsCheckBox == null)
                {
                    return;
                }

                notificationsCheckBox.Enabled = showTrayIconCheckBox.Checked;
                if (!showTrayIconCheckBox.Checked)
                {
                    notificationsCheckBox.Checked = false;
                }
            };
            layout.Controls.Add(showTrayIconCheckBox, 0, 3);
            layout.SetColumnSpan(showTrayIconCheckBox, 2);

            notificationsCheckBox = new CheckBox();
            notificationsCheckBox.Text = "Show tray notifications";
            notificationsCheckBox.Checked = Settings.ShowNotifications;
            notificationsCheckBox.Enabled = Settings.ShowTrayIcon;
            notificationsCheckBox.AutoSize = true;
            layout.Controls.Add(notificationsCheckBox, 0, 4);
            layout.SetColumnSpan(notificationsCheckBox, 2);

            layout.Controls.Add(MakeLabel("Wait after wake before restore"), 0, 5);
            delayNumeric = MakeNumber(Settings.RestoreDelaySeconds, 5, 30);
            layout.Controls.Add(delayNumeric, 1, 5);

            layout.Controls.Add(MakeLabel("Restore retry attempts"), 0, 6);
            retryAttemptsNumeric = MakeNumber(Settings.RestoreRetryAttempts, 1, 12);
            layout.Controls.Add(retryAttemptsNumeric, 1, 6);

            layout.Controls.Add(MakeLabel("Seconds between retries"), 0, 7);
            retryIntervalNumeric = MakeNumber(Settings.RestoreRetryIntervalSeconds, 5, 5);
            retryIntervalNumeric.Enabled = false;
            layout.Controls.Add(retryIntervalNumeric, 1, 7);

            TextBox pathsBox = new TextBox();
            pathsBox.ReadOnly = true;
            pathsBox.Multiline = true;
            pathsBox.ScrollBars = ScrollBars.Vertical;
            pathsBox.Text = "Settings folder:" + Environment.NewLine + settingsFolder + Environment.NewLine + Environment.NewLine + "Log file:" + Environment.NewLine + logPath;
            pathsBox.Dock = DockStyle.Fill;
            layout.Controls.Add(pathsBox, 0, 8);
            layout.SetColumnSpan(pathsBox, 2);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;

            Button saveButton = new Button();
            saveButton.Text = "Save";
            saveButton.Width = 90;
            saveButton.Click += delegate { SaveAndClose(); };

            Button cancelButton = new Button();
            cancelButton.Text = "Cancel";
            cancelButton.Width = 90;
            cancelButton.DialogResult = DialogResult.Cancel;

            Button openFolderButton = new Button();
            openFolderButton.Text = "Open Folder";
            openFolderButton.Width = 105;
            openFolderButton.Click += delegate { OpenSettingsFolder(); };

            buttons.Controls.Add(saveButton);
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(openFolderButton);
            layout.Controls.Add(buttons, 0, 9);
            layout.SetColumnSpan(buttons, 2);

            AcceptButton = saveButton;
            CancelButton = cancelButton;
        }

        public AppSettings Settings { get; private set; }

        private static Label MakeLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            return label;
        }

        private static NumericUpDown MakeNumber(int value, int min, int max)
        {
            NumericUpDown numeric = new NumericUpDown();
            numeric.Minimum = min;
            numeric.Maximum = max;
            numeric.Value = Math.Min(max, Math.Max(min, value));
            numeric.Width = 80;
            numeric.Anchor = AnchorStyles.Left;
            return numeric;
        }

        private void SaveAndClose()
        {
            Settings.StartWithWindows = startWithWindowsCheckBox.Checked;
            Settings.RestoreAfterWake = restoreAfterWakeCheckBox.Checked;
            Settings.ShowTrayIcon = showTrayIconCheckBox.Checked;
            Settings.ShowNotifications = notificationsCheckBox.Checked;
            Settings.RestoreDelaySeconds = (int)delayNumeric.Value;
            Settings.RestoreRetryAttempts = (int)retryAttemptsNumeric.Value;
            Settings.RestoreRetryIntervalSeconds = (int)retryIntervalNumeric.Value;
            Settings.Normalize();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void OpenSettingsFolder()
        {
            try
            {
                Process.Start(settingsFolder);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Could not open folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal sealed class LayoutService
    {
        private readonly string layoutPath;
        private readonly Logger logger;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();

        public LayoutService(Logger logger)
        {
            this.logger = logger;
            layoutPath = AppPaths.LayoutPath;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string oldLayoutPath = Path.Combine(localAppData, "MonitorLayoutKeeper", "layout.json");
            if (!File.Exists(layoutPath) && File.Exists(oldLayoutPath))
            {
                File.Copy(oldLayoutPath, layoutPath, false);
                logger.Info("Copied layout from earlier app name.");
            }
        }

        public int SaveLayout()
        {
            List<MonitorInfoModel> monitors = MonitorService.GetMonitors();
            List<WindowInfoModel> windows = WindowService.GetVisibleApplicationWindows(monitors);
            foreach (MonitorInfoModel monitor in monitors)
            {
                logger.Info("Monitor detected (save): #" + monitor.Index + " " + monitor.DeviceName + " " + monitor.FriendlyName + " " + monitor.DeviceId + " " + monitor.X + "," + monitor.Y + " " + monitor.Width + "x" + monitor.Height + (monitor.Primary ? " primary" : ""));
            }

            LayoutFile layout = new LayoutFile();
            layout.SavedAt = DateTime.Now.ToString("o");
            layout.Monitors = monitors;
            layout.Windows = windows;

            File.WriteAllText(layoutPath, serializer.Serialize(layout));
            return windows.Count;
        }

        public RestoreResult RestoreLayout()
        {
            if (!File.Exists(layoutPath))
            {
                logger.Info("Restore skipped. No saved layout file exists.");
                return new RestoreResult();
            }

            LayoutFile layout = serializer.Deserialize<LayoutFile>(File.ReadAllText(layoutPath));
            if (layout == null || layout.Windows == null)
            {
                logger.Info("Restore skipped. Saved layout file is empty or invalid.");
                return new RestoreResult();
            }

            List<MonitorInfoModel> currentMonitors = MonitorService.GetMonitors();
            foreach (MonitorInfoModel monitor in currentMonitors)
            {
                logger.Info("Monitor detected (restore): #" + monitor.Index + " " + monitor.DeviceName + " " + monitor.FriendlyName + " " + monitor.DeviceId + " " + monitor.X + "," + monitor.Y + " " + monitor.Width + "x" + monitor.Height + (monitor.Primary ? " primary" : ""));
            }

            List<MonitorInfoModel> expectedMonitors = GetExpectedMonitors(layout);
            List<MonitorInfoModel> missingMonitors = FindMissingExpectedMonitors(expectedMonitors, currentMonitors);

            if (missingMonitors.Count > 0)
            {
                foreach (MonitorInfoModel missing in missingMonitors)
                {
                    logger.Info("Waiting for saved monitor before restoring windows: #" + missing.Index + " " + missing.DeviceName + " " + missing.FriendlyName + " " + missing.DeviceId);
                }

                return new RestoreResult
                {
                    TopologyReady = false,
                    MissingMonitors = missingMonitors.Count,
                    PendingWindows = layout.Windows.Count
                };
            }

            int restored = 0;
            int pending = 0;
            HashSet<IntPtr> usedHandles = new HashSet<IntPtr>();
            List<NativeMethods.WindowHandleInfo> currentWindows = WindowService.GetCandidateWindowHandles();

            foreach (WindowInfoModel saved in layout.Windows)
            {
                MonitorInfoModel targetMonitor = FindTargetMonitor(saved, currentMonitors);
                if (targetMonitor == null)
                {
                    logger.Info("Window pending because monitor is missing: " + saved.ProcessName + " - " + saved.WindowTitle + " -> " + saved.MonitorDeviceName);
                    pending++;
                    continue;
                }

                NativeMethods.WindowHandleInfo current = FindMatchingWindow(saved, currentWindows, usedHandles);
                if (current.Handle == IntPtr.Zero)
                {
                    logger.Info("Window pending because it is not currently visible: " + saved.ProcessName + " - " + saved.WindowTitle);
                    pending++;
                    continue;
                }

                usedHandles.Add(current.Handle);
                RestoreWindow(saved, targetMonitor, current.Handle);
                logger.Info("Window restored: " + saved.ProcessName + " - " + saved.WindowTitle + " -> monitor #" + targetMonitor.Index + " " + targetMonitor.DeviceName);
                restored++;
            }

            return new RestoreResult { RestoredWindows = restored, PendingWindows = pending };
        }

        private static List<MonitorInfoModel> GetExpectedMonitors(LayoutFile layout)
        {
            if (layout.Monitors != null && layout.Monitors.Count > 0)
            {
                return layout.Monitors;
            }

            List<MonitorInfoModel> expected = new List<MonitorInfoModel>();
            foreach (WindowInfoModel window in layout.Windows)
            {
                MonitorInfoModel monitor = new MonitorInfoModel
                {
                    Index = window.MonitorIndex,
                    DeviceName = window.MonitorDeviceName,
                    DeviceId = window.MonitorDeviceId,
                    FriendlyName = window.MonitorFriendlyName
                };

                if (!expected.Any(existing => SameMonitorIdentity(existing, monitor)))
                {
                    expected.Add(monitor);
                }
            }

            return expected;
        }

        private static List<MonitorInfoModel> FindMissingExpectedMonitors(List<MonitorInfoModel> expectedMonitors, List<MonitorInfoModel> currentMonitors)
        {
            List<MonitorInfoModel> missing = new List<MonitorInfoModel>();
            HashSet<int> usedCurrentIndexes = new HashSet<int>();

            foreach (MonitorInfoModel expected in expectedMonitors)
            {
                MonitorInfoModel current = FindTargetMonitor(expected, currentMonitors, usedCurrentIndexes);
                if (current == null)
                {
                    missing.Add(expected);
                }
                else
                {
                    usedCurrentIndexes.Add(current.Index);
                }
            }

            return missing;
        }

        private static MonitorInfoModel FindTargetMonitor(WindowInfoModel saved, List<MonitorInfoModel> currentMonitors)
        {
            return FindTargetMonitor(new MonitorInfoModel
            {
                Index = saved.MonitorIndex,
                DeviceName = saved.MonitorDeviceName,
                DeviceId = saved.MonitorDeviceId,
                FriendlyName = saved.MonitorFriendlyName
            }, currentMonitors, null);
        }

        private static MonitorInfoModel FindTargetMonitor(MonitorInfoModel saved, List<MonitorInfoModel> currentMonitors)
        {
            return FindTargetMonitor(saved, currentMonitors, null);
        }

        private static MonitorInfoModel FindTargetMonitor(MonitorInfoModel saved, List<MonitorInfoModel> currentMonitors, HashSet<int> usedCurrentIndexes)
        {
            IEnumerable<MonitorInfoModel> available = currentMonitors;
            if (usedCurrentIndexes != null)
            {
                available = available.Where(m => !usedCurrentIndexes.Contains(m.Index));
            }

            MonitorInfoModel byDeviceId = available.FirstOrDefault(m => HasText(saved.DeviceId) && SameText(m.DeviceId, saved.DeviceId));
            if (byDeviceId != null)
            {
                return byDeviceId;
            }

            MonitorInfoModel byFriendlyName = FindUniqueByFriendlyName(available, saved.FriendlyName);
            if (byFriendlyName != null)
            {
                return byFriendlyName;
            }

            MonitorInfoModel byDeviceName = available.FirstOrDefault(m => HasText(saved.DeviceName) && SameText(m.DeviceName, saved.DeviceName));
            if (byDeviceName != null)
            {
                return byDeviceName;
            }

            return available.FirstOrDefault(m => saved.Index > 0 && m.Index == saved.Index);
        }

        private static MonitorInfoModel FindUniqueByFriendlyName(IEnumerable<MonitorInfoModel> monitors, string friendlyName)
        {
            if (!HasText(friendlyName))
            {
                return null;
            }

            List<MonitorInfoModel> matches = monitors.Where(m => SameText(m.FriendlyName, friendlyName)).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        private static bool SameMonitorIdentity(MonitorInfoModel left, MonitorInfoModel right)
        {
            if (HasText(left.DeviceId) && HasText(right.DeviceId))
            {
                return SameText(left.DeviceId, right.DeviceId);
            }

            return SameText(left.DeviceName, right.DeviceName) &&
                   SameText(left.FriendlyName, right.FriendlyName) &&
                   left.Index == right.Index;
        }

        private static NativeMethods.WindowHandleInfo FindMatchingWindow(WindowInfoModel saved, List<NativeMethods.WindowHandleInfo> currentWindows, HashSet<IntPtr> usedHandles)
        {
            IEnumerable<NativeMethods.WindowHandleInfo> candidates = currentWindows.Where(w => !usedHandles.Contains(w.Handle) && SameText(w.ProcessName, saved.ProcessName));

            NativeMethods.WindowHandleInfo exact = candidates.FirstOrDefault(w => SameText(w.Title, saved.WindowTitle));
            if (exact.Handle != IntPtr.Zero)
            {
                return exact;
            }

            return candidates.FirstOrDefault(w =>
                !string.IsNullOrEmpty(w.Title) &&
                !string.IsNullOrEmpty(saved.WindowTitle) &&
                (w.Title.IndexOf(saved.WindowTitle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 saved.WindowTitle.IndexOf(w.Title, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static void RestoreWindow(WindowInfoModel saved, MonitorInfoModel monitor, IntPtr handle)
        {
            Rectangle target = new Rectangle(
                monitor.X + saved.RelativeX,
                monitor.Y + saved.RelativeY,
                Math.Max(80, saved.Width),
                Math.Max(60, saved.Height));

            if (saved.Maximized)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
            }
            else if (NativeMethods.IsIconic(handle))
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
            }

            NativeMethods.SetWindowPos(
                handle,
                IntPtr.Zero,
                target.X,
                target.Y,
                target.Width,
                target.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

            if (saved.Maximized)
            {
                NativeMethods.ShowWindow(handle, NativeMethods.SW_MAXIMIZE);
            }
        }

        private static bool SameText(string left, string right)
        {
            return string.Equals(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasText(string value)
        {
            return !string.IsNullOrWhiteSpace(value);
        }
    }

    internal static class MonitorService
    {
        public static List<MonitorInfoModel> GetMonitors()
        {
            return Screen.AllScreens
                .OrderBy(s => s.Bounds.Left)
                .ThenBy(s => s.Bounds.Top)
                .Select((screen, i) =>
                {
                    NativeMethods.DisplayDeviceDetails details = NativeMethods.GetDisplayDeviceDetails(screen.DeviceName);
                    return new MonitorInfoModel
                    {
                        Index = i + 1,
                        DeviceName = screen.DeviceName,
                        DeviceId = details.DeviceId,
                        DeviceKey = details.DeviceKey,
                        FriendlyName = details.FriendlyName,
                        X = screen.Bounds.X,
                        Y = screen.Bounds.Y,
                        Width = screen.Bounds.Width,
                        Height = screen.Bounds.Height,
                        Primary = screen.Primary
                    };
                })
                .ToList();
        }
    }

    internal static class WindowService
    {
        public static List<WindowInfoModel> GetVisibleApplicationWindows(List<MonitorInfoModel> monitors)
        {
            int ownPid = Process.GetCurrentProcess().Id;
            List<NativeMethods.WindowHandleInfo> handles = GetCandidateWindowHandles()
                .Where(w => w.ProcessId != ownPid)
                .ToList();

            List<WindowInfoModel> windows = new List<WindowInfoModel>();
            foreach (NativeMethods.WindowHandleInfo handle in handles)
            {
                Rectangle rect = NativeMethods.GetExtendedWindowRect(handle.Handle);
                if (rect.Width < 40 || rect.Height < 40)
                {
                    continue;
                }

                IntPtr monitorHandle = NativeMethods.MonitorFromWindow(handle.Handle, NativeMethods.MONITOR_DEFAULTTONEAREST);
                string deviceName = NativeMethods.GetMonitorDeviceName(monitorHandle);
                MonitorInfoModel monitor = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
                if (monitor == null)
                {
                    monitor = monitors.FirstOrDefault();
                }

                NativeMethods.WINDOWPLACEMENT placement = NativeMethods.GetWindowPlacement(handle.Handle);
                bool maximized = placement.showCmd == NativeMethods.SW_SHOWMAXIMIZED;

                windows.Add(new WindowInfoModel
                {
                    ProcessName = handle.ProcessName,
                    WindowTitle = handle.Title,
                    MonitorIndex = monitor == null ? 0 : monitor.Index,
                    MonitorDeviceName = monitor == null ? "" : monitor.DeviceName,
                    MonitorDeviceId = monitor == null ? "" : monitor.DeviceId,
                    MonitorFriendlyName = monitor == null ? "" : monitor.FriendlyName,
                    X = rect.X,
                    Y = rect.Y,
                    Width = rect.Width,
                    Height = rect.Height,
                    RelativeX = monitor == null ? rect.X : rect.X - monitor.X,
                    RelativeY = monitor == null ? rect.Y : rect.Y - monitor.Y,
                    Maximized = maximized
                });
            }

            return windows;
        }

        public static List<NativeMethods.WindowHandleInfo> GetCandidateWindowHandles()
        {
            List<NativeMethods.WindowHandleInfo> result = new List<NativeMethods.WindowHandleInfo>();

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsCloaked(hWnd))
                {
                    return true;
                }

                if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
                {
                    return true;
                }

                int titleLength = NativeMethods.GetWindowTextLength(hWnd);
                if (titleLength <= 0)
                {
                    return true;
                }

                StringBuilder title = new StringBuilder(titleLength + 1);
                NativeMethods.GetWindowText(hWnd, title, title.Capacity);

                uint processId;
                NativeMethods.GetWindowThreadProcessId(hWnd, out processId);

                string processName;
                try
                {
                    processName = Process.GetProcessById((int)processId).ProcessName;
                }
                catch
                {
                    return true;
                }

                result.Add(new NativeMethods.WindowHandleInfo
                {
                    Handle = hWnd,
                    ProcessId = (int)processId,
                    ProcessName = processName,
                    Title = title.ToString()
                });

                return true;
            }, IntPtr.Zero);

            return result;
        }
    }

    public sealed class LayoutFile
    {
        public string SavedAt { get; set; }
        public List<MonitorInfoModel> Monitors { get; set; }
        public List<WindowInfoModel> Windows { get; set; }
    }

    public sealed class MonitorInfoModel
    {
        public int Index { get; set; }
        public string DeviceName { get; set; }
        public string DeviceId { get; set; }
        public string DeviceKey { get; set; }
        public string FriendlyName { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Primary { get; set; }
    }

    public sealed class WindowInfoModel
    {
        public string ProcessName { get; set; }
        public string WindowTitle { get; set; }
        public int MonitorIndex { get; set; }
        public string MonitorDeviceName { get; set; }
        public string MonitorDeviceId { get; set; }
        public string MonitorFriendlyName { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int RelativeX { get; set; }
        public int RelativeY { get; set; }
        public bool Maximized { get; set; }
    }

    public sealed class RestoreResult
    {
        public RestoreResult()
        {
            TopologyReady = true;
        }

        public int RestoredWindows { get; set; }
        public int PendingWindows { get; set; }
        public int MissingMonitors { get; set; }
        public bool TopologyReady { get; set; }
    }

    internal static class NativeMethods
    {
        public const int MONITOR_DEFAULTTONEAREST = 2;
        public const int SW_RESTORE = 9;
        public const int SW_MAXIMIZE = 3;
        public const int SW_SHOWMAXIMIZED = 3;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        public static Rectangle GetExtendedWindowRect(IntPtr hWnd)
        {
            RECT rect;
            if (DwmGetWindowAttribute(hWnd, 9, out rect, Marshal.SizeOf(typeof(RECT))) == 0)
            {
                return rect.ToRectangle();
            }

            GetWindowRect(hWnd, out rect);
            return rect.ToRectangle();
        }

        public static WINDOWPLACEMENT GetWindowPlacement(IntPtr hWnd)
        {
            WINDOWPLACEMENT placement = new WINDOWPLACEMENT();
            placement.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
            GetWindowPlacement(hWnd, ref placement);
            return placement;
        }

        public static string GetMonitorDeviceName(IntPtr monitor)
        {
            MONITORINFOEX info = new MONITORINFOEX();
            info.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            if (GetMonitorInfo(monitor, ref info))
            {
                return info.szDevice;
            }

            return "";
        }

        public static DisplayDeviceDetails GetDisplayDeviceDetails(string displayDeviceName)
        {
            DISPLAY_DEVICE display = new DISPLAY_DEVICE();
            display.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            if (!EnumDisplayDevices(displayDeviceName, 0, ref display, 0))
            {
                return new DisplayDeviceDetails
                {
                    FriendlyName = displayDeviceName,
                    DeviceId = "",
                    DeviceKey = ""
                };
            }

            return new DisplayDeviceDetails
            {
                FriendlyName = string.IsNullOrWhiteSpace(display.DeviceString) ? displayDeviceName : display.DeviceString,
                DeviceId = display.DeviceID ?? "",
                DeviceKey = display.DeviceKey ?? ""
            };
        }

        public static bool IsCloaked(IntPtr hWnd)
        {
            int cloaked;
            try
            {
                int result = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int)));
                return result == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        public struct WindowHandleInfo
        {
            public IntPtr Handle;
            public int ProcessId;
            public string ProcessName;
            public string Title;
        }

        public sealed class DisplayDeviceDetails
        {
            public string FriendlyName { get; set; }
            public string DeviceId { get; set; }
            public string DeviceKey { get; set; }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public Rectangle ToRectangle()
            {
                return Rectangle.FromLTRB(Left, Top, Right, Bottom);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }
    }
}
