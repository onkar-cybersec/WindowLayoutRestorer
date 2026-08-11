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
[assembly: System.Reflection.AssemblyVersion("2.4.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.4.1.0")]

namespace WindowLayoutRestorer
{
    internal static class Program
    {
        private static Mutex singleInstanceMutex;
        private static EventWaitHandle showWindowEvent;

        [STAThread]
        private static void Main(string[] args)
        {
            LaunchOptions launchOptions = LaunchOptions.Parse(args);
            NativeMethods.EnableBestDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (launchOptions.UninstallHelper)
            {
                InstallerService.FinishUninstall(launchOptions.InstallDirectory, launchOptions.RemoveData, launchOptions.ParentProcessId);
                return;
            }

            if (launchOptions.Uninstall)
            {
                InstallerService.UninstallInteractive();
                return;
            }

            if (launchOptions.Install || (!launchOptions.BackgroundOnly && !launchOptions.Portable && !InstallerService.IsInstalledCopy()))
            {
                InstallerService.InstallInteractive();
                return;
            }

            bool createdNew;
            singleInstanceMutex = new Mutex(true, "WindowLayoutRestorer.SingleInstance", out createdNew);
            showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "WindowLayoutRestorer.ShowWindow");
            if (!createdNew)
            {
                if (!launchOptions.BackgroundOnly)
                {
                    showWindowEvent.Set();
                }
                return;
            }

            try
            {
                Application.Run(new BackgroundApplicationContext(launchOptions, showWindowEvent));
            }
            finally
            {
                singleInstanceMutex.ReleaseMutex();
            }
        }

    }

    internal sealed class LaunchOptions
    {
        public bool BackgroundOnly { get; private set; }
        public bool Install { get; private set; }
        public bool Uninstall { get; private set; }
        public bool UninstallHelper { get; private set; }
        public bool Portable { get; private set; }
        public bool RemoveData { get; private set; }
        public string InstallDirectory { get; private set; }
        public int ParentProcessId { get; private set; }

        public static LaunchOptions Parse(string[] args)
        {
            LaunchOptions options = new LaunchOptions();
            string[] input = args ?? new string[0];
            for (int i = 0; i < input.Length; i++)
            {
                string rawArg = input[i];
                string arg = (rawArg ?? "").Trim().ToLowerInvariant();
                if (arg == "--background" || arg == "/background")
                {
                    options.BackgroundOnly = true;
                }
                else if (arg == "--install" || arg == "/install")
                {
                    options.Install = true;
                }
                else if (arg == "--uninstall" || arg == "/uninstall")
                {
                    options.Uninstall = true;
                }
                else if (arg == "--portable" || arg == "/portable")
                {
                    options.Portable = true;
                }
                else if (arg == "--uninstall-helper" && i + 3 < input.Length)
                {
                    options.UninstallHelper = true;
                    options.InstallDirectory = input[++i];
                    options.RemoveData = string.Equals(input[++i], "true", StringComparison.OrdinalIgnoreCase);
                    int parentPid;
                    int.TryParse(input[++i], out parentPid);
                    options.ParentProcessId = parentPid;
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

        public static string AutoLayoutPath
        {
            get { return Path.Combine(AppDataDirectory, "autosave-layout.json"); }
        }

        public static string LogPath
        {
            get { return Path.Combine(AppDataDirectory, "WindowLayoutRestorer.log"); }
        }
    }

    internal static class AppIcon
    {
        private static Icon icon;

        public static Icon Current
        {
            get
            {
                if (icon == null)
                {
                    try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                    catch { icon = SystemIcons.Application; }
                }
                return icon;
            }
        }
    }

    public sealed class AppSettings
    {
        public AppSettings()
        {
            StartWithWindows = true;
            RestoreAfterWake = true;
            RestoreDelaySeconds = 0;
            RestoreRetryAttempts = 1;
            RestoreRetryIntervalSeconds = 1;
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
            // These legacy properties remain only so older settings files deserialize.
            // Restore timing is automatic and the app never creates tray UI.
            StartWithWindows = true;
            RestoreAfterWake = true;
            RestoreDelaySeconds = 0;
            RestoreRetryAttempts = 1;
            RestoreRetryIntervalSeconds = 1;
            ShowTrayIcon = false;
            ShowNotifications = false;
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
        public string LogPath
        {
            get { return ""; }
        }

        public Logger()
        {
            // The app is intentionally silent. Remove files created by older versions.
            TryDelete(AppPaths.LogPath);
            TryDelete(Path.Combine(AppPaths.AppDataDirectory, "WindowLayoutRestorer.old.log"));
        }

        public void Info(string message)
        {
            // No-op by design: background operation leaves no log trace.
        }

        public void Error(string message, Exception ex)
        {
            // Runtime failures are contained so logging can never affect restoration.
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Cleanup is best effort only.
            }
        }
    }

    internal static class InstallerService
    {
        public const string Version = "2.4.1";
        private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowLayoutRestorer";
        private const string StartupKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "Window Layout Restorer";

        public static string InstallDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WindowLayoutRestorer"); }
        }

        public static string InstalledExecutablePath
        {
            get { return Path.Combine(InstallDirectory, "Window Layout Restorer.exe"); }
        }

        private static string StartMenuDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Window Layout Restorer"); }
        }

        public static bool IsInstalledCopy()
        {
            try
            {
                return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExecutablePath), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void InstallInteractive()
        {
            using (InstallForm form = new InstallForm(InstallDirectory))
            {
                if (form.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    Install(form.CreateDesktopShortcut);
                    MessageBox.Show(
                        "Window Layout Restorer was installed successfully and is now running silently in the background.",
                        "Installation complete",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Installation failed." + Environment.NewLine + Environment.NewLine + ex.Message, "Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static void Install(bool createDesktopShortcut)
        {
            SignalInstalledInstanceExit();
            Directory.CreateDirectory(InstallDirectory);
            if (!string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExecutablePath), StringComparison.OrdinalIgnoreCase))
            {
                Exception copyError = null;
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    try
                    {
                        File.Copy(Application.ExecutablePath, InstalledExecutablePath, true);
                        copyError = null;
                        break;
                    }
                    catch (Exception ex)
                    {
                        copyError = ex;
                        Thread.Sleep(250);
                    }
                }
                if (copyError != null) throw copyError;
            }

            Logger logger = new Logger();
            AppSettings settings = new AppSettings();
            settings.StartWithWindows = true;
            settings.RestoreAfterWake = true;
            settings.ShowTrayIcon = false;
            settings.ShowNotifications = false;
            new SettingsRepository(logger).Save(settings);
            StartupManager.Apply(settings, logger, InstalledExecutablePath);

            Directory.CreateDirectory(StartMenuDirectory);
            CreateShortcut(Path.Combine(StartMenuDirectory, "Window Layout Restorer.lnk"), InstalledExecutablePath, "", "Restore and protect desktop window layouts");
            CreateShortcut(Path.Combine(StartMenuDirectory, "Uninstall Window Layout Restorer.lnk"), InstalledExecutablePath, "--uninstall", "Remove Window Layout Restorer");

            string desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Window Layout Restorer.lnk");
            if (createDesktopShortcut)
            {
                CreateShortcut(desktopShortcut, InstalledExecutablePath, "", "Open Window Layout Restorer");
            }
            else if (File.Exists(desktopShortcut))
            {
                File.Delete(desktopShortcut);
            }

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath))
            {
                if (key == null) throw new InvalidOperationException("Could not register the uninstaller.");
                key.SetValue("DisplayName", AppPaths.AppName);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", "Onkar Cybersec");
                key.SetValue("InstallLocation", InstallDirectory);
                key.SetValue("DisplayIcon", InstalledExecutablePath);
                key.SetValue("UninstallString", "\"" + InstalledExecutablePath + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + InstalledExecutablePath + "\" --uninstall");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", Math.Max(1, (int)(new FileInfo(InstalledExecutablePath).Length / 1024)), RegistryValueKind.DWord);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = InstalledExecutablePath,
                Arguments = "--background",
                UseShellExecute = true
            });
        }

        public static void UninstallInteractive()
        {
            using (UninstallForm form = new UninstallForm())
            {
                if (form.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    BeginUninstall(form.RemoveUserData);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Uninstall failed." + Environment.NewLine + Environment.NewLine + ex.Message, "Uninstall", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static void BeginUninstall(bool removeData)
        {
            SignalInstalledInstanceExit();

            using (RegistryKey startup = Registry.CurrentUser.OpenSubKey(StartupKeyPath, true))
            {
                if (startup != null) startup.DeleteValue(StartupValueName, false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false);

            if (Directory.Exists(StartMenuDirectory))
            {
                Directory.Delete(StartMenuDirectory, true);
            }
            string desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Window Layout Restorer.lnk");
            if (File.Exists(desktopShortcut)) File.Delete(desktopShortcut);

            string helperPath = Path.Combine(Path.GetTempPath(), "WindowLayoutRestorer-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(Application.ExecutablePath, helperPath, true);
            Process.Start(new ProcessStartInfo
            {
                FileName = helperPath,
                Arguments = "--uninstall-helper \"" + InstallDirectory + "\" " + (removeData ? "true" : "false") + " " + Process.GetCurrentProcess().Id,
                UseShellExecute = false
            });
        }

        public static void FinishUninstall(string installDirectory, bool removeData, int parentProcessId)
        {
            try
            {
                if (parentProcessId > 0)
                {
                    try { Process.GetProcessById(parentProcessId).WaitForExit(10000); } catch { }
                }
                Thread.Sleep(700);

                string expected = Path.GetFullPath(InstallDirectory).TrimEnd(Path.DirectorySeparatorChar);
                string requested = Path.GetFullPath(installDirectory ?? "").TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(expected, requested, StringComparison.OrdinalIgnoreCase) && Directory.Exists(requested))
                {
                    for (int attempt = 0; attempt < 20 && Directory.Exists(requested); attempt++)
                    {
                        try { Directory.Delete(requested, true); }
                        catch { Thread.Sleep(250); }
                    }
                }
                if (removeData && Directory.Exists(AppPaths.AppDataDirectory))
                {
                    Directory.Delete(AppPaths.AppDataDirectory, true);
                }
            }
            catch
            {
                // The registrations are already removed; locked files can be cleaned up on reboot.
            }
            finally
            {
                NativeMethods.MoveFileEx(Application.ExecutablePath, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
            }
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
            Type shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
            shortcutType.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
            shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(targetPath) });
            shortcutType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { description });
            shortcutType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetPath + ",0" });
            shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }

        private static void SignalInstalledInstanceExit()
        {
            using (EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "WindowLayoutRestorer.ExitRequested"))
            {
                exitEvent.Set();
            }

            foreach (Process process in Process.GetProcessesByName("Window Layout Restorer"))
            {
                if (process.Id == Process.GetCurrentProcess().Id) continue;
                try
                {
                    if (string.Equals(process.MainModule.FileName, InstalledExecutablePath, StringComparison.OrdinalIgnoreCase))
                    {
                        process.WaitForExit(5000);
                    }
                }
                catch { }
            }
        }
    }

    internal static class StartupManager
    {
        private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "Window Layout Restorer";

        public static void Apply(AppSettings settings, Logger logger)
        {
            Apply(settings, logger, Application.ExecutablePath);
        }

        public static void Apply(AppSettings settings, Logger logger, string executablePath)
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
                        string command = "\"" + executablePath + "\" --background";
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

    internal sealed class BackgroundApplicationContext : ApplicationContext
    {
        private const int ResumeRestoreDelayMilliseconds = 200;
        private const int StartupRestoreDelayMilliseconds = 350;
        private const int DisplaySettleDelayMilliseconds = 250;
        private const int FastRetryMilliseconds = 200;
        private const int SlowRetryMilliseconds = 1000;
        private const int FastRestoreWindowMilliseconds = 3000;
        private const int RestoreDeadlineSeconds = 45;
        private readonly Logger logger;
        private readonly SettingsRepository settingsRepository;
        private readonly LayoutService layoutService;
        private readonly System.Windows.Forms.Timer restoreTimer;
        private readonly System.Windows.Forms.Timer activationTimer;
        private readonly System.Windows.Forms.Timer autoSaveTimer;
        private readonly EventWaitHandle showWindowEvent;
        private readonly EventWaitHandle exitRequestedEvent;
        private AppSettings settings;
        private bool restorePending;
        private DateTime restoreStartedUtc;
        private DateTime restoreRetryDeadlineUtc;
        private DateTime lastDisplayChangeUtc;
        private DashboardForm dashboard;

        public BackgroundApplicationContext(LaunchOptions launchOptions, EventWaitHandle showWindowEvent)
        {
            this.showWindowEvent = showWindowEvent;
            exitRequestedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "WindowLayoutRestorer.ExitRequested");
            logger = new Logger();
            logger.Info("Application startup. EXE path: " + Application.ExecutablePath);

            settingsRepository = new SettingsRepository(logger);
            settings = settingsRepository.Load();
            if (launchOptions == null || !launchOptions.Portable)
            {
                StartupManager.Apply(settings, logger);
            }

            layoutService = new LayoutService(logger);
            restoreTimer = new System.Windows.Forms.Timer();
            restoreTimer.Interval = FastRetryMilliseconds;
            restoreTimer.Tick += RestoreTimerOnTick;
            activationTimer = new System.Windows.Forms.Timer();
            activationTimer.Interval = 300;
            activationTimer.Tick += delegate
            {
                if (exitRequestedEvent.WaitOne(0))
                {
                    ExitThread();
                    return;
                }
                if (this.showWindowEvent != null && this.showWindowEvent.WaitOne(0))
                {
                    ShowDashboard();
                }
            };
            activationTimer.Start();
            autoSaveTimer = new System.Windows.Forms.Timer();
            autoSaveTimer.Interval = 1500;
            autoSaveTimer.Tick += delegate
            {
                autoSaveTimer.Interval = 15000;
                if (!restorePending && DateTime.UtcNow - lastDisplayChangeUtc > TimeSpan.FromSeconds(2))
                {
                    layoutService.SaveAutomaticLayout();
                    RefreshDashboard();
                }
            };
            autoSaveTimer.Start();

            bool interactiveLaunch = launchOptions == null || !launchOptions.BackgroundOnly;

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            if (interactiveLaunch)
            {
                ShowDashboard();
            }
            else if (settings.RestoreAfterWake)
            {
                // A long hibernate or Windows Fast Startup can recreate the background
                // process instead of resuming it. Recover the saved layout on startup too.
                QueueRestore(StartupRestoreDelayMilliseconds);
            }
        }

        private void ShowDashboard()
        {
            if (dashboard == null || dashboard.IsDisposed)
            {
                dashboard = new DashboardForm(
                    delegate { QueueRestore(1); },
                    delegate { ExitThread(); });
                dashboard.FormClosed += delegate { dashboard = null; };
            }

            RefreshDashboard();
            dashboard.Show();
            if (dashboard.WindowState == FormWindowState.Minimized)
            {
                dashboard.WindowState = FormWindowState.Normal;
            }
            dashboard.Activate();
        }

        private void RefreshDashboard()
        {
            if (dashboard == null || dashboard.IsDisposed)
            {
                return;
            }

            dashboard.RefreshOverview(layoutService.GetSummary(), MonitorService.GetMonitors());
        }

        private void QueueRestore(int initialDelayMilliseconds)
        {
            DateTime now = DateTime.UtcNow;
            restorePending = true;
            restoreStartedUtc = now;
            restoreRetryDeadlineUtc = now.AddSeconds(RestoreDeadlineSeconds);
            ScheduleRestoreAttempt(initialDelayMilliseconds);
            if (dashboard != null && !dashboard.IsDisposed)
            {
                dashboard.SetStatus("Restoring layout", "Waiting for displays and applications to become ready...", true);
            }
        }

        private void ScheduleRestoreAttempt(int delayMilliseconds)
        {
            restoreTimer.Stop();
            restoreTimer.Interval = Math.Max(1, delayMilliseconds);
            restoreTimer.Start();
        }

        private void RestoreTimerOnTick(object sender, EventArgs e)
        {
            if (!restorePending)
            {
                restoreTimer.Stop();
                return;
            }

            restoreTimer.Stop();
            if (DateTime.UtcNow > restoreRetryDeadlineUtc)
            {
                restorePending = false;
                RefreshDashboard();
                return;
            }

            try
            {
                RestoreResult result = layoutService.RestoreLayout();
                if (result.PendingWindows == 0)
                {
                    restorePending = false;
                    RefreshDashboard();
                    if (dashboard != null && !dashboard.IsDisposed)
                    {
                        dashboard.SetStatus("Layout restored", result.RestoredWindows + " windows are in position.", false);
                    }
                }
                else
                {
                    int elapsedMilliseconds = (int)(DateTime.UtcNow - restoreStartedUtc).TotalMilliseconds;
                    ScheduleRestoreAttempt(elapsedMilliseconds < FastRestoreWindowMilliseconds ? FastRetryMilliseconds : SlowRetryMilliseconds);
                }
            }
            catch (Exception ex)
            {
                logger.Error("Restore failed.", ex);
                ScheduleRestoreAttempt(SlowRetryMilliseconds);
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                logger.Info("Sleep or hibernate detected.");
                if (layoutService.SaveAutomaticLayout())
                {
                    logger.Info("Last-known-good automatic layout captured before suspend.");
                }
                else
                {
                    logger.Info("Suspend snapshot was degraded; keeping the earlier good layout.");
                }
            }
            else if (e.Mode == PowerModes.Resume)
            {
                logger.Info("Wake/resume detected.");
                if (settings.RestoreAfterWake)
                {
                    QueueRestore(ResumeRestoreDelayMilliseconds);
                }
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            lastDisplayChangeUtc = DateTime.UtcNow;
            if (restorePending)
            {
                // Coalesce Windows' burst of topology notifications before moving anything.
                ScheduleRestoreAttempt(DisplaySettleDelayMilliseconds);
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock && !restorePending)
            {
                layoutService.SaveAutomaticLayout();
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock && settings.RestoreAfterWake)
            {
                if (restorePending)
                {
                    ScheduleRestoreAttempt(1);
                }
                else
                {
                    QueueRestore(1);
                }
            }
        }

        protected override void ExitThreadCore()
        {
            logger.Info("Application exit requested.");
            restoreTimer.Stop();
            activationTimer.Stop();
            autoSaveTimer.Stop();
            exitRequestedEvent.Dispose();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            base.ExitThreadCore();
        }
    }

    internal sealed class InstallForm : Form
    {
        private readonly CheckBox desktopCheckBox;

        public InstallForm(string installDirectory)
        {
            Text = "Install " + AppPaths.AppName;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(650, 480);
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9.5f);
            Icon = AppIcon.Current;

            Panel banner = new Panel();
            banner.Dock = DockStyle.Top;
            banner.Height = 138;
            banner.BackColor = Color.FromArgb(15, 23, 42);
            Controls.Add(banner);

            Label icon = MakeLabel("▣", 32f, FontStyle.Bold, Color.FromArgb(96, 165, 250));
            icon.Location = new Point(38, 35);
            banner.Controls.Add(icon);
            Label title = MakeLabel("Window Layout Restorer", 20f, FontStyle.Bold, Color.White);
            title.Location = new Point(94, 29);
            banner.Controls.Add(title);
            Label subtitle = MakeLabel("Keep your desktop organized across sleep, wake, and display reconnects.", 10f, FontStyle.Regular, Color.FromArgb(203, 213, 225));
            subtitle.Location = new Point(97, 72);
            banner.Controls.Add(subtitle);

            Label heading = MakeLabel("Ready to install", 14f, FontStyle.Bold, Color.FromArgb(15, 23, 42));
            heading.Location = new Point(40, 166);
            Controls.Add(heading);
            Label pathLabel = MakeLabel("Install location", 8.5f, FontStyle.Bold, Color.FromArgb(71, 85, 105));
            pathLabel.Location = new Point(42, 205);
            Controls.Add(pathLabel);
            TextBox pathBox = new TextBox();
            pathBox.ReadOnly = true;
            pathBox.Text = installDirectory;
            pathBox.Location = new Point(42, 228);
            pathBox.Size = new Size(566, 28);
            pathBox.BackColor = Color.FromArgb(248, 250, 252);
            pathBox.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(pathBox);

            Label automatic = MakeLabel("Automatic mode", 10f, FontStyle.Bold, Color.FromArgb(15, 23, 42));
            automatic.Location = new Point(42, 280);
            Controls.Add(automatic);
            Label automaticDetail = MakeLabel("Starts with Windows, captures layouts automatically, and stays hidden with no tray icon.", 9f, FontStyle.Regular, Color.FromArgb(71, 85, 105));
            automaticDetail.Location = new Point(42, 307);
            Controls.Add(automaticDetail);
            desktopCheckBox = MakeCheckBox("Create a desktop shortcut", true, 42, 348);
            Controls.Add(desktopCheckBox);

            Label scope = MakeLabel("Installs only for your Windows account. Administrator access is not required.", 8.5f, FontStyle.Regular, Color.FromArgb(100, 116, 139));
            scope.Location = new Point(42, 391);
            Controls.Add(scope);

            Button cancel = MakeButton("Cancel", Color.White, Color.FromArgb(15, 23, 42), 104);
            cancel.Location = new Point(382, 425);
            cancel.FlatAppearance.BorderSize = 1;
            cancel.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            Button install = MakeButton("Install", Color.FromArgb(37, 99, 235), Color.White, 116);
            install.Location = new Point(492, 425);
            install.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(install);
            AcceptButton = install;
            CancelButton = cancel;
        }

        public bool CreateDesktopShortcut { get { return desktopCheckBox.Checked; } }

        private static CheckBox MakeCheckBox(string text, bool value, int x, int y)
        {
            CheckBox checkBox = new CheckBox();
            checkBox.Text = text;
            checkBox.Checked = value;
            checkBox.AutoSize = true;
            checkBox.Location = new Point(x, y);
            checkBox.ForeColor = Color.FromArgb(30, 41, 59);
            return checkBox;
        }

        private static Label MakeLabel(string text, float size, FontStyle style, Color color)
        {
            Label label = new Label();
            label.Text = text;
            label.Font = new Font("Segoe UI", size, style);
            label.ForeColor = color;
            label.AutoSize = true;
            return label;
        }

        private static Button MakeButton(string text, Color background, Color foreground, int width)
        {
            Button button = new Button();
            button.Text = text;
            button.Size = new Size(width, 38);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = background;
            button.ForeColor = foreground;
            button.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            button.Cursor = Cursors.Hand;
            return button;
        }
    }

    internal sealed class UninstallForm : Form
    {
        private readonly CheckBox removeDataCheckBox;

        public UninstallForm()
        {
            Text = "Uninstall " + AppPaths.AppName;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(540, 310);
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9.5f);
            Icon = AppIcon.Current;

            Panel banner = new Panel();
            banner.Dock = DockStyle.Top;
            banner.Height = 86;
            banner.BackColor = Color.FromArgb(15, 23, 42);
            Controls.Add(banner);
            Label title = new Label();
            title.Text = "Uninstall Window Layout Restorer";
            title.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(30, 27);
            banner.Controls.Add(title);

            Label question = new Label();
            question.Text = "Remove Window Layout Restorer from this computer?";
            question.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            question.ForeColor = Color.FromArgb(15, 23, 42);
            question.AutoSize = true;
            question.Location = new Point(30, 117);
            Controls.Add(question);
            Label detail = new Label();
            detail.Text = "The background process, startup entry, shortcuts, and installed app will be removed.";
            detail.ForeColor = Color.FromArgb(71, 85, 105);
            detail.AutoSize = true;
            detail.Location = new Point(31, 151);
            Controls.Add(detail);

            removeDataCheckBox = new CheckBox();
            removeDataCheckBox.Text = "Also remove saved layouts and settings";
            removeDataCheckBox.AutoSize = true;
            removeDataCheckBox.Location = new Point(31, 194);
            Controls.Add(removeDataCheckBox);

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.Size = new Size(100, 38);
            cancel.Location = new Point(306, 246);
            cancel.FlatStyle = FlatStyle.Flat;
            cancel.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            cancel.BackColor = Color.White;
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            Button uninstall = new Button();
            uninstall.Text = "Uninstall";
            uninstall.Size = new Size(104, 38);
            uninstall.Location = new Point(412, 246);
            uninstall.FlatStyle = FlatStyle.Flat;
            uninstall.FlatAppearance.BorderSize = 0;
            uninstall.BackColor = Color.FromArgb(220, 38, 38);
            uninstall.ForeColor = Color.White;
            uninstall.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            uninstall.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(uninstall);
            AcceptButton = uninstall;
            CancelButton = cancel;
        }

        public bool RemoveUserData { get { return removeDataCheckBox.Checked; } }
    }

    internal sealed class DashboardForm : Form
    {
        private static readonly Color Navy = Color.FromArgb(15, 23, 42);
        private static readonly Color Slate = Color.FromArgb(71, 85, 105);
        private static readonly Color Canvas = Color.FromArgb(244, 247, 251);
        private static readonly Color Accent = Color.FromArgb(37, 99, 235);
        private static readonly Color Success = Color.FromArgb(5, 150, 105);
        private readonly Action restoreAction;
        private readonly Action exitAction;
        private readonly Label statusTitle;
        private readonly Label statusDetail;
        private readonly Label statusIndicator;
        private readonly Label windowsValue;
        private readonly Label monitorsValue;
        private readonly Label savedValue;
        private bool allowClose;

        public DashboardForm(Action restoreAction, Action exitAction)
        {
            this.restoreAction = restoreAction;
            this.exitAction = exitAction;

            Text = AppPaths.AppName;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(900, 480);
            ClientSize = new Size(1020, 540);
            BackColor = Canvas;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            Icon = AppIcon.Current;

            Panel sidebar = BuildSidebar();
            Controls.Add(sidebar);

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Padding = new Padding(32, 26, 32, 28);
            content.BackColor = Canvas;
            Controls.Add(content);
            content.BringToFront();

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 126));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.Controls.Add(layout);

            Panel heading = new Panel();
            heading.Dock = DockStyle.Fill;
            heading.BackColor = Canvas;
            Label pageTitle = MakeLabel("Overview", 24f, FontStyle.Bold, Navy);
            pageTitle.Location = new Point(0, 0);
            Label pageSubtitle = MakeLabel("Keep every window exactly where you left it.", 10f, FontStyle.Regular, Slate);
            pageSubtitle.Location = new Point(2, 40);
            heading.Controls.Add(pageTitle);
            heading.Controls.Add(pageSubtitle);
            layout.Controls.Add(heading, 0, 0);

            Panel statusCard = MakeCard();
            statusIndicator = MakeLabel("●", 16f, FontStyle.Regular, Success);
            statusIndicator.Location = new Point(20, 22);
            statusTitle = MakeLabel("Protection is active", 12f, FontStyle.Bold, Navy);
            statusTitle.Location = new Point(52, 15);
            statusDetail = MakeLabel("Layouts will restore automatically after wake.", 9f, FontStyle.Regular, Slate);
            statusDetail.Location = new Point(54, 43);
            statusCard.Controls.Add(statusIndicator);
            statusCard.Controls.Add(statusTitle);
            statusCard.Controls.Add(statusDetail);
            layout.Controls.Add(statusCard, 0, 1);

            TableLayoutPanel metrics = new TableLayoutPanel();
            metrics.Dock = DockStyle.Fill;
            metrics.ColumnCount = 3;
            metrics.RowCount = 1;
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
            metrics.Padding = new Padding(0);
            windowsValue = AddMetricCard(metrics, 0, "PROTECTED WINDOWS", "—", "Captured automatically");
            monitorsValue = AddMetricCard(metrics, 1, "DISPLAYS ONLINE", "—", "Currently connected");
            savedValue = AddMetricCard(metrics, 2, "LAST CAPTURE", "Not yet", "Most recent protected layout");
            layout.Controls.Add(metrics, 0, 3);

            Panel actions = MakeCard();
            Label actionTitle = MakeLabel("Automatic protection", 11f, FontStyle.Bold, Navy);
            actionTitle.Location = new Point(20, 15);
            Button restoreButton = MakeButton("Restore now", Color.White, Navy, 138);
            restoreButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            restoreButton.FlatAppearance.BorderSize = 1;
            restoreButton.Location = new Point(20, 49);
            restoreButton.Click += delegate { this.restoreAction(); };
            Label actionHint = MakeLabel("Layouts are captured automatically while the desktop is stable. No manual save is needed.", 9f, FontStyle.Regular, Slate);
            actionHint.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            actionHint.AutoSize = false;
            actionHint.TextAlign = ContentAlignment.MiddleRight;
            actionHint.Location = new Point(370, 48);
            actionHint.Size = new Size(360, 40);
            actions.Resize += delegate { actionHint.Left = Math.Max(200, actions.ClientSize.Width - actionHint.Width - 20); };
            actions.Controls.Add(actionTitle);
            actions.Controls.Add(restoreButton);
            actions.Controls.Add(actionHint);
            layout.Controls.Add(actions, 0, 4);

            FormClosing += DashboardFormClosing;
        }

        private Panel BuildSidebar()
        {
            Panel sidebar = new Panel();
            sidebar.Dock = DockStyle.Left;
            sidebar.Width = 220;
            sidebar.BackColor = Navy;
            sidebar.Padding = new Padding(18, 24, 18, 20);

            Label mark = MakeLabel("▣", 22f, FontStyle.Bold, Color.FromArgb(96, 165, 250));
            mark.Location = new Point(20, 25);
            Label brand = MakeLabel("Window Layout", 13f, FontStyle.Bold, Color.White);
            brand.Location = new Point(58, 24);
            Label brand2 = MakeLabel("Restorer", 10f, FontStyle.Regular, Color.FromArgb(148, 163, 184));
            brand2.Location = new Point(59, 49);
            Label credit = MakeLabel("Built by Onkar", 7.25f, FontStyle.Regular, Color.FromArgb(100, 116, 139));
            credit.Location = new Point(59, 72);
            LinkLabel profile = new LinkLabel();
            profile.Text = "GitHub: onkar-cybersec";
            profile.Font = new Font("Segoe UI", 7.25f, FontStyle.Regular);
            profile.LinkColor = Color.FromArgb(96, 165, 250);
            profile.ActiveLinkColor = Color.FromArgb(147, 197, 253);
            profile.VisitedLinkColor = profile.LinkColor;
            profile.AutoSize = true;
            profile.Location = new Point(59, 88);
            profile.LinkClicked += delegate
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "https://github.com/onkar-cybersec",
                        UseShellExecute = true
                    });
                }
                catch
                {
                    // Opening the optional profile link must never affect the app.
                }
            };
            sidebar.Controls.Add(mark);
            sidebar.Controls.Add(brand);
            sidebar.Controls.Add(brand2);
            sidebar.Controls.Add(credit);
            sidebar.Controls.Add(profile);

            Button overview = MakeNavButton("  Overview", true);
            overview.Location = new Point(18, 112);
            sidebar.Controls.Add(overview);

            Label footer = MakeLabel("Runs invisibly after you close this window. No tray icon is created.", 8.5f, FontStyle.Regular, Color.FromArgb(148, 163, 184));
            footer.AutoSize = false;
            footer.Size = new Size(180, 42);
            footer.Location = new Point(20, 408);
            footer.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            sidebar.Controls.Add(footer);

            Button exit = MakeNavButton("  Exit application", false);
            exit.Location = new Point(18, 464);
            exit.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            exit.Click += delegate
            {
                allowClose = true;
                exitAction();
                Close();
            };
            sidebar.Controls.Add(exit);
            return sidebar;
        }

        public void RefreshOverview(LayoutSummary summary, List<MonitorInfoModel> monitors)
        {
            windowsValue.Text = summary != null && summary.HasLayout ? summary.WindowCount.ToString() : "0";
            monitorsValue.Text = (monitors == null ? 0 : monitors.Count).ToString();
            savedValue.Text = summary != null && summary.HasLayout && summary.SavedAt != DateTime.MinValue
                ? FriendlyTime(summary.SavedAt)
                : "Not yet";
        }

        public void SetStatus(string title, string detail, bool busy)
        {
            statusTitle.Text = title;
            statusDetail.Text = detail;
            statusIndicator.Text = busy ? "◌" : "●";
            statusIndicator.ForeColor = busy ? Accent : Success;
        }

        private void DashboardFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        }

        private static string FriendlyTime(DateTime value)
        {
            TimeSpan age = DateTime.Now - value;
            if (age.TotalMinutes < 1) return "Just now";
            if (age.TotalHours < 1) return ((int)age.TotalMinutes) + " min ago";
            if (age.TotalDays < 1) return ((int)age.TotalHours) + " hr ago";
            return value.ToString("d MMM, h:mm tt");
        }

        private static Panel MakeCard()
        {
            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;
            panel.Margin = new Padding(5);
            panel.BackColor = Color.White;
            panel.Paint += delegate(object sender, PaintEventArgs e)
            {
                Control control = (Control)sender;
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, control.ClientSize.Width - 1, control.ClientSize.Height - 1);
                }
            };
            return panel;
        }

        private static Label AddMetricCard(TableLayoutPanel parent, int column, string caption, string value, string detail)
        {
            Panel card = MakeCard();
            card.Margin = new Padding(column == 0 ? 0 : 6, 0, column == 2 ? 0 : 6, 0);
            Label captionLabel = MakeLabel(caption, 8f, FontStyle.Bold, Slate);
            captionLabel.Location = new Point(18, 16);
            Label valueLabel = MakeLabel(value, 23f, FontStyle.Bold, Navy);
            valueLabel.Location = new Point(17, 40);
            Label detailLabel = MakeLabel(detail, 8.5f, FontStyle.Regular, Slate);
            detailLabel.Location = new Point(19, 85);
            card.Controls.Add(captionLabel);
            card.Controls.Add(valueLabel);
            card.Controls.Add(detailLabel);
            parent.Controls.Add(card, column, 0);
            return valueLabel;
        }

        private static Label MakeLabel(string text, float size, FontStyle style, Color color)
        {
            Label label = new Label();
            label.Text = text;
            label.Font = new Font("Segoe UI", size, style);
            label.ForeColor = color;
            label.AutoSize = true;
            return label;
        }

        private static Button MakeButton(string text, Color background, Color foreground, int width)
        {
            Button button = new Button();
            button.Text = text;
            button.Size = new Size(width, 38);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = background;
            button.ForeColor = foreground;
            button.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            button.Cursor = Cursors.Hand;
            return button;
        }

        private static Button MakeNavButton(string text, bool selected)
        {
            Button button = new Button();
            button.Text = text;
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Size = new Size(184, 40);
            button.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = selected ? Color.FromArgb(30, 41, 59) : Navy;
            button.ForeColor = selected ? Color.White : Color.FromArgb(203, 213, 225);
            button.Font = new Font("Segoe UI", 9.5f, selected ? FontStyle.Bold : FontStyle.Regular);
            button.Cursor = Cursors.Hand;
            return button;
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

            Text = "Settings — " + AppPaths.AppName;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(620, 470);
            BackColor = Color.FromArgb(244, 247, 251);
            Font = new Font("Segoe UI", 9.5f);
            Icon = AppIcon.Current;

            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(28, 24, 28, 22);
            layout.BackColor = BackColor;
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
            title.Text = "Settings";
            title.Font = new Font("Segoe UI", 20f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(15, 23, 42);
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
            pathsBox.BackColor = Color.White;
            pathsBox.ForeColor = Color.FromArgb(71, 85, 105);
            pathsBox.BorderStyle = BorderStyle.FixedSingle;
            layout.Controls.Add(pathsBox, 0, 8);
            layout.SetColumnSpan(pathsBox, 2);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;

            Button saveButton = new Button();
            saveButton.Text = "Save";
            saveButton.Size = new Size(100, 36);
            saveButton.FlatStyle = FlatStyle.Flat;
            saveButton.FlatAppearance.BorderSize = 0;
            saveButton.BackColor = Color.FromArgb(37, 99, 235);
            saveButton.ForeColor = Color.White;
            saveButton.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            saveButton.Click += delegate { SaveAndClose(); };

            Button cancelButton = new Button();
            cancelButton.Text = "Cancel";
            cancelButton.Size = new Size(100, 36);
            cancelButton.FlatStyle = FlatStyle.Flat;
            cancelButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            cancelButton.BackColor = Color.White;
            cancelButton.DialogResult = DialogResult.Cancel;

            Button openFolderButton = new Button();
            openFolderButton.Text = "Open Folder";
            openFolderButton.Size = new Size(110, 36);
            openFolderButton.FlatStyle = FlatStyle.Flat;
            openFolderButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            openFolderButton.BackColor = Color.White;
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
        private const int MonitorStableMilliseconds = 300;
        private readonly string layoutPath;
        private readonly string autoLayoutPath;
        private readonly Logger logger;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly Dictionary<string, MonitorStabilityState> monitorStability =
            new Dictionary<string, MonitorStabilityState>(StringComparer.OrdinalIgnoreCase);

        public LayoutService(Logger logger)
        {
            this.logger = logger;
            layoutPath = AppPaths.LayoutPath;
            autoLayoutPath = AppPaths.AutoLayoutPath;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string oldLayoutPath = Path.Combine(localAppData, "MonitorLayoutKeeper", "layout.json");
            if (!File.Exists(layoutPath) && File.Exists(oldLayoutPath))
            {
                File.Copy(oldLayoutPath, layoutPath, false);
                logger.Info("Copied layout from earlier app name.");
            }
        }

        public bool SaveAutomaticLayout()
        {
            try
            {
                LayoutFile current = CaptureLayout();
                if (current.Windows.Count == 0)
                {
                    return false;
                }

                LayoutFile baseline = ReadLayout(autoLayoutPath) ?? ReadLayout(layoutPath);
                if (baseline != null && baseline.Windows != null && baseline.Windows.Count > 0)
                {
                    int baselineMonitorCount = baseline.Monitors == null ? 0 : baseline.Monitors.Count;
                    if (current.Monitors.Count < baselineMonitorCount)
                    {
                        return false;
                    }

                    if (current.Windows.Count < Math.Max(1, (int)Math.Ceiling(baseline.Windows.Count * 0.60)))
                    {
                        return false;
                    }

                    if (CountUsedMonitors(current) < CountUsedMonitors(baseline))
                    {
                        return false;
                    }

                    if (AllWindowsOnPrimary(current) && !AllWindowsOnPrimary(baseline))
                    {
                        return false;
                    }
                }

                WriteLayout(autoLayoutPath, current);
                return true;
            }
            catch (Exception ex)
            {
                logger.Error("Could not update the automatic layout.", ex);
                return false;
            }
        }

        private LayoutFile CaptureLayout()
        {
            List<MonitorInfoModel> monitors = MonitorService.GetMonitors();
            List<WindowInfoModel> windows = WindowService.GetVisibleApplicationWindows(monitors);

            LayoutFile layout = new LayoutFile();
            layout.LayoutVersion = 2;
            layout.SavedAt = DateTime.Now.ToString("o");
            layout.CaptureReason = "automatic";
            layout.Monitors = monitors;
            layout.Windows = windows;
            return layout;
        }

        public LayoutSummary GetSummary()
        {
            try
            {
                LayoutFile layout = GetPreferredLayout();
                if (layout == null)
                {
                    return new LayoutSummary();
                }

                DateTime savedAt;
                DateTime.TryParse(layout.SavedAt, out savedAt);
                return new LayoutSummary
                {
                    HasLayout = true,
                    SavedAt = savedAt,
                    WindowCount = layout.Windows == null ? 0 : layout.Windows.Count,
                    MonitorCount = layout.Monitors == null ? 0 : layout.Monitors.Count
                };
            }
            catch (Exception ex)
            {
                logger.Error("Could not read layout summary.", ex);
                return new LayoutSummary();
            }
        }

        public RestoreResult RestoreLayout()
        {
            LayoutFile layout = GetPreferredLayout();
            if (layout == null || layout.Windows == null)
            {
                logger.Info("Restore skipped. Saved layout file is empty or invalid.");
                return new RestoreResult();
            }

            logger.Info("Restoring " + layout.CaptureReason + " layout saved at " + layout.SavedAt + ".");

            List<MonitorInfoModel> currentMonitors = MonitorService.GetMonitors();
            HashSet<string> stableMonitorKeys = UpdateMonitorStability(currentMonitors);
            foreach (MonitorInfoModel monitor in currentMonitors)
            {
                logger.Info("Monitor detected (restore): #" + monitor.Index + " " + monitor.DeviceName + " " + monitor.FriendlyName + " " + monitor.DeviceId + " " + monitor.X + "," + monitor.Y + " " + monitor.Width + "x" + monitor.Height + (monitor.Primary ? " primary" : ""));
            }

            List<MonitorInfoModel> expectedMonitors = GetExpectedMonitors(layout);
            List<MonitorInfoModel> missingMonitors = FindMissingExpectedMonitors(expectedMonitors, currentMonitors);
            bool allowIndexFallback = currentMonitors.Count >= expectedMonitors.Count;

            int restored = 0;
            int pending = 0;
            HashSet<IntPtr> usedHandles = new HashSet<IntPtr>();
            List<NativeMethods.WindowHandleInfo> currentWindows = WindowService.GetCandidateWindowHandles();
            List<WindowRestoreOperation> operations = new List<WindowRestoreOperation>();

            foreach (WindowInfoModel saved in layout.Windows)
            {
                // Restore each display independently. A slow USB/DisplayLink monitor no
                // longer blocks windows whose target displays are already available.
                MonitorInfoModel targetMonitor = FindTargetMonitor(saved, currentMonitors, allowIndexFallback);
                if (targetMonitor == null)
                {
                    logger.Info("Window pending because monitor is missing: " + saved.ProcessName + " - " + saved.WindowTitle + " -> " + saved.MonitorDeviceName);
                    pending++;
                    continue;
                }

                if (!stableMonitorKeys.Contains(GetMonitorStabilityKey(targetMonitor)))
                {
                    logger.Info("Window pending while monitor geometry settles: " + saved.ProcessName + " - " + saved.WindowTitle);
                    pending++;
                    continue;
                }

                MonitorInfoModel savedMonitor = FindSavedMonitor(saved, layout.Monitors);
                Rectangle targetFrame = BuildTargetRectangle(saved, savedMonitor, targetMonitor, layout.LayoutVersion);

                NativeMethods.WindowHandleInfo current = FindMatchingWindow(saved, currentWindows, usedHandles, targetFrame, currentMonitors, targetMonitor);
                if (current.Handle == IntPtr.Zero)
                {
                    logger.Info("Window pending because it is not currently visible: " + saved.ProcessName + " - " + saved.WindowTitle);
                    pending++;
                    continue;
                }

                usedHandles.Add(current.Handle);
                WindowRestoreOperation operation = BuildRestoreOperation(saved, targetMonitor, current.Handle, currentMonitors, targetFrame);
                if (operation != null)
                {
                    operations.Add(operation);
                }
                restored++;
            }

            ApplyRestoreOperations(operations);
            return new RestoreResult
            {
                RestoredWindows = restored,
                PendingWindows = pending,
                MissingMonitors = missingMonitors.Count,
                TopologyReady = missingMonitors.Count == 0
            };
        }

        private LayoutFile GetPreferredLayout()
        {
            LayoutFile automatic = ReadLayout(autoLayoutPath);
            return automatic ?? ReadLayout(layoutPath);
        }

        private LayoutFile ReadLayout(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return serializer.Deserialize<LayoutFile>(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                logger.Error("Could not read saved layout: " + path, ex);
                return null;
            }
        }

        private void WriteLayout(string path, LayoutFile layout)
        {
            string temporaryPath = path + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, serializer.Serialize(layout));
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null, true);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        private HashSet<string> UpdateMonitorStability(List<MonitorInfoModel> monitors)
        {
            DateTime now = DateTime.UtcNow;
            HashSet<string> currentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> stableKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (MonitorInfoModel monitor in monitors ?? new List<MonitorInfoModel>())
            {
                string key = GetMonitorStabilityKey(monitor);
                string geometry = GetMonitorGeometrySignature(monitor);
                currentKeys.Add(key);

                MonitorStabilityState state;
                if (!monitorStability.TryGetValue(key, out state) || !SameText(state.Geometry, geometry))
                {
                    state = new MonitorStabilityState
                    {
                        Geometry = geometry,
                        StableSinceUtc = now
                    };
                    monitorStability[key] = state;
                }

                if ((now - state.StableSinceUtc).TotalMilliseconds >= MonitorStableMilliseconds)
                {
                    stableKeys.Add(key);
                }
            }

            foreach (string oldKey in monitorStability.Keys.Where(key => !currentKeys.Contains(key)).ToList())
            {
                monitorStability.Remove(oldKey);
            }

            return stableKeys;
        }

        private static string GetMonitorStabilityKey(MonitorInfoModel monitor)
        {
            if (monitor == null)
            {
                return "";
            }

            if (HasText(monitor.DeviceId))
            {
                return "id:" + monitor.DeviceId;
            }

            if (HasText(monitor.DeviceName))
            {
                return "name:" + monitor.DeviceName;
            }

            return "index:" + monitor.Index;
        }

        private static string GetMonitorGeometrySignature(MonitorInfoModel monitor)
        {
            return string.Join("|", new[]
            {
                monitor.X.ToString(), monitor.Y.ToString(), monitor.Width.ToString(), monitor.Height.ToString(),
                monitor.WorkAreaX.ToString(), monitor.WorkAreaY.ToString(),
                monitor.WorkAreaWidth.ToString(), monitor.WorkAreaHeight.ToString()
            });
        }

        private static MonitorInfoModel FindSavedMonitor(WindowInfoModel window, List<MonitorInfoModel> monitors)
        {
            if (window == null || monitors == null)
            {
                return null;
            }

            return monitors.FirstOrDefault(monitor =>
                (HasText(window.MonitorDeviceId) && SameText(monitor.DeviceId, window.MonitorDeviceId)) ||
                (HasText(window.MonitorDeviceName) && SameText(monitor.DeviceName, window.MonitorDeviceName)) ||
                (window.MonitorIndex > 0 && monitor.Index == window.MonitorIndex));
        }

        private static int CountUsedMonitors(LayoutFile layout)
        {
            if (layout == null || layout.Windows == null) return 0;
            return layout.Windows
                .Select(w => HasText(w.MonitorDeviceId) ? w.MonitorDeviceId : (w.MonitorDeviceName ?? "") + "|" + w.MonitorIndex)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
        }

        private static bool AllWindowsOnPrimary(LayoutFile layout)
        {
            if (layout == null || layout.Windows == null || layout.Windows.Count == 0 || layout.Monitors == null)
            {
                return false;
            }

            MonitorInfoModel primary = layout.Monitors.FirstOrDefault(m => m.Primary);
            if (primary == null) return false;
            return layout.Windows.All(w =>
                (HasText(primary.DeviceId) && SameText(w.MonitorDeviceId, primary.DeviceId)) ||
                SameText(w.MonitorDeviceName, primary.DeviceName));
        }

        private static List<MonitorInfoModel> GetExpectedMonitors(LayoutFile layout)
        {
            // Only displays that actually contain saved windows can block a restore.
            // An unused, slow USB display must not delay the entire desktop.
            List<MonitorInfoModel> expected = new List<MonitorInfoModel>();
            foreach (WindowInfoModel window in layout.Windows)
            {
                MonitorInfoModel monitor = layout.Monitors == null ? null : layout.Monitors.FirstOrDefault(savedMonitor =>
                    (HasText(window.MonitorDeviceId) && SameText(savedMonitor.DeviceId, window.MonitorDeviceId)) ||
                    (HasText(window.MonitorDeviceName) && SameText(savedMonitor.DeviceName, window.MonitorDeviceName)) ||
                    (window.MonitorIndex > 0 && savedMonitor.Index == window.MonitorIndex));
                if (monitor == null)
                {
                    monitor = new MonitorInfoModel
                    {
                        Index = window.MonitorIndex,
                        DeviceName = window.MonitorDeviceName,
                        DeviceId = window.MonitorDeviceId,
                        FriendlyName = window.MonitorFriendlyName
                    };
                }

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
            bool allowFallback = currentMonitors.Count >= expectedMonitors.Count;

            foreach (MonitorInfoModel expected in expectedMonitors)
            {
                MonitorInfoModel current = FindTargetMonitor(expected, currentMonitors, usedCurrentIndexes, allowFallback);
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

        private static MonitorInfoModel FindTargetMonitor(WindowInfoModel saved, List<MonitorInfoModel> currentMonitors, bool allowFallback)
        {
            return FindTargetMonitor(new MonitorInfoModel
            {
                Index = saved.MonitorIndex,
                DeviceName = saved.MonitorDeviceName,
                DeviceId = saved.MonitorDeviceId,
                FriendlyName = saved.MonitorFriendlyName
            }, currentMonitors, null, allowFallback);
        }

        private static MonitorInfoModel FindTargetMonitor(MonitorInfoModel saved, List<MonitorInfoModel> currentMonitors, HashSet<int> usedCurrentIndexes, bool allowFallback)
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

            // Device-name and index fallback are safe only after the complete number of
            // expected displays is online; before then Windows can temporarily renumber them.
            if (!allowFallback)
            {
                return null;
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

        private static Rectangle BuildTargetRectangle(WindowInfoModel saved, MonitorInfoModel savedMonitor, MonitorInfoModel targetMonitor, int layoutVersion)
        {
            bool useWorkArea = layoutVersion >= 2 && savedMonitor != null &&
                savedMonitor.WorkAreaWidth > 0 && savedMonitor.WorkAreaHeight > 0 &&
                targetMonitor.WorkAreaWidth > 0 && targetMonitor.WorkAreaHeight > 0;

            Rectangle sourceArea = useWorkArea
                ? new Rectangle(savedMonitor.WorkAreaX, savedMonitor.WorkAreaY, savedMonitor.WorkAreaWidth, savedMonitor.WorkAreaHeight)
                : new Rectangle(
                    savedMonitor == null ? targetMonitor.X : savedMonitor.X,
                    savedMonitor == null ? targetMonitor.Y : savedMonitor.Y,
                    savedMonitor == null || savedMonitor.Width <= 0 ? targetMonitor.Width : savedMonitor.Width,
                    savedMonitor == null || savedMonitor.Height <= 0 ? targetMonitor.Height : savedMonitor.Height);
            Rectangle targetArea = useWorkArea
                ? new Rectangle(targetMonitor.WorkAreaX, targetMonitor.WorkAreaY, targetMonitor.WorkAreaWidth, targetMonitor.WorkAreaHeight)
                : new Rectangle(targetMonitor.X, targetMonitor.Y, targetMonitor.Width, targetMonitor.Height);

            double scaleX = sourceArea.Width > 0 ? targetArea.Width / (double)sourceArea.Width : 1.0;
            double scaleY = sourceArea.Height > 0 ? targetArea.Height / (double)sourceArea.Height : 1.0;
            int relativeX = useWorkArea ? saved.WorkAreaRelativeX : saved.RelativeX;
            int relativeY = useWorkArea ? saved.WorkAreaRelativeY : saved.RelativeY;
            Rectangle target = new Rectangle(
                targetArea.X + Scale(relativeX, scaleX),
                targetArea.Y + Scale(relativeY, scaleY),
                Math.Max(80, Scale(saved.Width, scaleX)),
                Math.Max(60, Scale(saved.Height, scaleY)));

            bool geometryChanged = sourceArea.Width != targetArea.Width || sourceArea.Height != targetArea.Height;
            return geometryChanged ? KeepTitleBarReachable(target, targetArea) : target;
        }

        private static int Scale(int value, double factor)
        {
            return (int)Math.Round(value * factor, MidpointRounding.AwayFromZero);
        }

        private static Rectangle KeepTitleBarReachable(Rectangle rectangle, Rectangle workArea)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0)
            {
                return rectangle;
            }

            const int minimumVisibleWidth = 96;
            const int titleBarHeight = 32;
            int minX = workArea.Left - Math.Max(0, rectangle.Width - minimumVisibleWidth);
            int maxX = workArea.Right - Math.Min(minimumVisibleWidth, workArea.Width);
            int maxY = workArea.Bottom - Math.Min(titleBarHeight, workArea.Height);
            int x = Math.Max(minX, Math.Min(maxX, rectangle.X));
            int y = Math.Max(workArea.Top, Math.Min(maxY, rectangle.Y));
            return new Rectangle(x, y, rectangle.Width, rectangle.Height);
        }

        private static NativeMethods.WindowHandleInfo FindMatchingWindow(
            WindowInfoModel saved,
            List<NativeMethods.WindowHandleInfo> currentWindows,
            HashSet<IntPtr> usedHandles,
            Rectangle targetFrame,
            List<MonitorInfoModel> currentMonitors,
            MonitorInfoModel targetMonitor)
        {
            return currentWindows
                .Where(window => !usedHandles.Contains(window.Handle) && SameText(window.ProcessName, saved.ProcessName))
                .Select(window => new
                {
                    Window = window,
                    Frame = NativeMethods.GetExtendedWindowRect(window.Handle)
                })
                .Select(window => new
                {
                    Window = window.Window,
                    TitleScore = GetTitleMatchScore(saved.WindowTitle, window.Window.Title),
                    OnTargetMonitor = IsRectangleOnMonitor(window.Frame, currentMonitors, targetMonitor),
                    Distance = GetRectangleDistance(window.Frame, targetFrame)
                })
                .Where(candidate => candidate.TitleScore > 0)
                .OrderByDescending(candidate => candidate.TitleScore)
                .ThenByDescending(candidate => candidate.OnTargetMonitor)
                .ThenBy(candidate => candidate.Distance)
                .Select(candidate => candidate.Window)
                .FirstOrDefault();
        }

        private static int GetTitleMatchScore(string savedTitle, string currentTitle)
        {
            if (!HasText(savedTitle) || !HasText(currentTitle))
            {
                return 0;
            }

            if (SameText(savedTitle, currentTitle))
            {
                return 100000;
            }

            if (savedTitle.IndexOf(currentTitle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                currentTitle.IndexOf(savedTitle, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int shorterLength = Math.Min(savedTitle.Length, currentTitle.Length);
                int longerLength = Math.Max(savedTitle.Length, currentTitle.Length);
                return 50000 + ((shorterLength * 10000) / Math.Max(1, longerLength));
            }

            return 0;
        }

        private static bool IsRectangleOnMonitor(Rectangle rectangle, List<MonitorInfoModel> monitors, MonitorInfoModel targetMonitor)
        {
            MonitorInfoModel currentMonitor = MonitorService.FindBestMonitor(rectangle, monitors);
            return currentMonitor != null && targetMonitor != null &&
                ((HasText(targetMonitor.DeviceId) && SameText(currentMonitor.DeviceId, targetMonitor.DeviceId)) ||
                 (HasText(targetMonitor.DeviceName) && SameText(currentMonitor.DeviceName, targetMonitor.DeviceName)));
        }

        private static long GetRectangleDistance(Rectangle current, Rectangle target)
        {
            return Math.Abs((long)current.Left - target.Left) +
                   Math.Abs((long)current.Top - target.Top) +
                   Math.Abs((long)current.Width - target.Width) +
                   Math.Abs((long)current.Height - target.Height);
        }

        private static WindowRestoreOperation BuildRestoreOperation(WindowInfoModel saved, MonitorInfoModel monitor, IntPtr handle, List<MonitorInfoModel> currentMonitors, Rectangle target)
        {

            NativeMethods.WINDOWPLACEMENT placement = NativeMethods.GetWindowPlacement(handle);
            bool currentlyMaximized = placement.showCmd == NativeMethods.SW_SHOWMAXIMIZED;
            bool currentlyMinimized = NativeMethods.IsIconic(handle);
            Rectangle currentRectangle = NativeMethods.GetExtendedWindowRect(handle);
            MonitorInfoModel currentMonitor = MonitorService.FindBestMonitor(currentRectangle, currentMonitors);
            bool onTargetMonitor = currentMonitor != null &&
                ((HasText(monitor.DeviceId) && SameText(currentMonitor.DeviceId, monitor.DeviceId)) ||
                 (HasText(monitor.DeviceName) && SameText(currentMonitor.DeviceName, monitor.DeviceName)));

            // Retried restores used to unmaximize and maximize every matched window again.
            // Leave a window alone once it has reached the requested monitor and state so
            // retries for late-starting apps do not cause the whole desktop to flicker.
            if (saved.Maximized && currentlyMaximized && onTargetMonitor)
            {
                return null;
            }

            if (!saved.Maximized && !currentlyMaximized && !currentlyMinimized &&
                RectanglesClose(currentRectangle, target, 2))
            {
                return null;
            }

            return new WindowRestoreOperation
            {
                Handle = handle,
                Target = target,
                WasMaximized = currentlyMaximized,
                WasMinimized = currentlyMinimized,
                ShouldMaximize = saved.Maximized
            };
        }

        private static void ApplyRestoreOperations(List<WindowRestoreOperation> operations)
        {
            if (operations == null || operations.Count == 0)
            {
                return;
            }

            foreach (WindowRestoreOperation operation in operations)
            {
                NativeMethods.SetTransitionsDisabled(operation.Handle, true);
            }

            try
            {
                // A maximized window can be moved directly while retaining its state. Only
                // normalize windows when the saved state actually requires it.
                foreach (WindowRestoreOperation operation in operations)
                {
                    if (!operation.ShouldMaximize && (operation.WasMaximized || operation.WasMinimized))
                    {
                        NativeMethods.ShowWindow(operation.Handle, NativeMethods.SW_RESTORE);
                    }
                    else if (operation.ShouldMaximize && operation.WasMinimized)
                    {
                        NativeMethods.ShowWindow(operation.Handle, NativeMethods.SW_RESTORE);
                    }
                }

                foreach (WindowRestoreOperation operation in operations)
                {
                    // Capture the current non-client margins after normalizing state. DWM's
                    // visible frame excludes invisible resize borders, while SetWindowPos
                    // expects the full outer window rectangle.
                    operation.PositioningTarget = NativeMethods.GetPositioningWindowRect(operation.Handle, operation.Target);
                }

                uint flags = NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
                IntPtr deferred = NativeMethods.BeginDeferWindowPos(operations.Count);
                bool useDeferred = deferred != IntPtr.Zero;
                if (useDeferred)
                {
                    foreach (WindowRestoreOperation operation in operations)
                    {
                        IntPtr updated = NativeMethods.DeferWindowPos(
                            deferred,
                            operation.Handle,
                            IntPtr.Zero,
                            operation.PositioningTarget.X,
                            operation.PositioningTarget.Y,
                            operation.PositioningTarget.Width,
                            operation.PositioningTarget.Height,
                            flags);
                        if (updated == IntPtr.Zero)
                        {
                            useDeferred = false;
                            break;
                        }
                        deferred = updated;
                    }
                }

                if (useDeferred)
                {
                    useDeferred = NativeMethods.EndDeferWindowPos(deferred);
                }

                if (!useDeferred)
                {
                    foreach (WindowRestoreOperation operation in operations)
                    {
                        NativeMethods.SetWindowPos(
                            operation.Handle,
                            IntPtr.Zero,
                            operation.PositioningTarget.X,
                            operation.PositioningTarget.Y,
                            operation.PositioningTarget.Width,
                            operation.PositioningTarget.Height,
                            flags);
                    }
                }

                // Some applications adjust their non-client frame during WM_WINDOWPOSCHANGED.
                // Correct only measurable residual drift while transitions are still hidden.
                foreach (WindowRestoreOperation operation in operations.Where(item => !item.ShouldMaximize))
                {
                    Rectangle actual = NativeMethods.GetExtendedWindowRect(operation.Handle);
                    if (!RectanglesClose(actual, operation.Target, 2))
                    {
                        Rectangle correction = NativeMethods.GetPositioningWindowRect(operation.Handle, operation.Target);
                        NativeMethods.SetWindowPos(
                            operation.Handle,
                            IntPtr.Zero,
                            correction.X,
                            correction.Y,
                            correction.Width,
                            correction.Height,
                            flags);
                    }
                }

                foreach (WindowRestoreOperation operation in operations)
                {
                    if (operation.ShouldMaximize && !NativeMethods.IsZoomed(operation.Handle))
                    {
                        NativeMethods.ShowWindow(operation.Handle, NativeMethods.SW_MAXIMIZE);
                    }
                }

                NativeMethods.FlushDesktopComposition();
            }
            finally
            {
                foreach (WindowRestoreOperation operation in operations)
                {
                    NativeMethods.SetTransitionsDisabled(operation.Handle, false);
                }
            }
        }

        private sealed class WindowRestoreOperation
        {
            public IntPtr Handle { get; set; }
            public Rectangle Target { get; set; }
            public Rectangle PositioningTarget { get; set; }
            public bool WasMaximized { get; set; }
            public bool WasMinimized { get; set; }
            public bool ShouldMaximize { get; set; }
        }

        private sealed class MonitorStabilityState
        {
            public string Geometry { get; set; }
            public DateTime StableSinceUtc { get; set; }
        }

        private static bool RectanglesClose(Rectangle current, Rectangle target, int tolerance)
        {
            return Math.Abs(current.Left - target.Left) <= tolerance &&
                   Math.Abs(current.Top - target.Top) <= tolerance &&
                   Math.Abs(current.Width - target.Width) <= tolerance &&
                   Math.Abs(current.Height - target.Height) <= tolerance;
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
                        WorkAreaX = screen.WorkingArea.X,
                        WorkAreaY = screen.WorkingArea.Y,
                        WorkAreaWidth = screen.WorkingArea.Width,
                        WorkAreaHeight = screen.WorkingArea.Height,
                        Primary = screen.Primary
                    };
                })
                .ToList();
        }

        public static MonitorInfoModel FindBestMonitor(Rectangle windowRectangle, List<MonitorInfoModel> monitors)
        {
            MonitorInfoModel best = null;
            long bestArea = -1;
            foreach (MonitorInfoModel monitor in monitors ?? new List<MonitorInfoModel>())
            {
                Rectangle bounds = new Rectangle(monitor.X, monitor.Y, monitor.Width, monitor.Height);
                Rectangle overlap = Rectangle.Intersect(windowRectangle, bounds);
                long area = overlap.IsEmpty ? 0 : (long)overlap.Width * overlap.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = monitor;
                }
            }

            if (bestArea > 0 || best == null)
            {
                return best;
            }

            double windowCenterX = windowRectangle.Left + (windowRectangle.Width / 2.0);
            double windowCenterY = windowRectangle.Top + (windowRectangle.Height / 2.0);
            return monitors.OrderBy(m =>
            {
                double dx = windowCenterX - (m.X + (m.Width / 2.0));
                double dy = windowCenterY - (m.Y + (m.Height / 2.0));
                return (dx * dx) + (dy * dy);
            }).FirstOrDefault();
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
                // Preserve the user's minimized state; minimized windows should never be
                // forced open as a side effect of restoring the desktop.
                if (NativeMethods.IsIconic(handle.Handle))
                {
                    continue;
                }

                Rectangle rect = NativeMethods.GetExtendedWindowRect(handle.Handle);
                if (rect.Width < 40 || rect.Height < 40)
                {
                    continue;
                }

                MonitorInfoModel monitor = MonitorService.FindBestMonitor(rect, monitors);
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
                    WorkAreaRelativeX = monitor == null ? rect.X : rect.X - monitor.WorkAreaX,
                    WorkAreaRelativeY = monitor == null ? rect.Y : rect.Y - monitor.WorkAreaY,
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
                if (string.Equals(title.ToString(), "Program Manager", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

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
        public int LayoutVersion { get; set; }
        public string SavedAt { get; set; }
        public string CaptureReason { get; set; }
        public List<MonitorInfoModel> Monitors { get; set; }
        public List<WindowInfoModel> Windows { get; set; }
    }

    public sealed class LayoutSummary
    {
        public bool HasLayout { get; set; }
        public DateTime SavedAt { get; set; }
        public int WindowCount { get; set; }
        public int MonitorCount { get; set; }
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
        public int WorkAreaX { get; set; }
        public int WorkAreaY { get; set; }
        public int WorkAreaWidth { get; set; }
        public int WorkAreaHeight { get; set; }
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
        public int WorkAreaRelativeX { get; set; }
        public int WorkAreaRelativeY { get; set; }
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
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public const int MONITOR_DEFAULTTONEAREST = 2;
        public const int SW_RESTORE = 9;
        public const int SW_MAXIMIZE = 3;
        public const int SW_SHOWMAXIMIZED = 3;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_NOOWNERZORDER = 0x0200;
        public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;
        public const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;
        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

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
        public static extern IntPtr BeginDeferWindowPos(int nNumWindows);

        [DllImport("user32.dll")]
        public static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(ProcessDpiAwareness awareness);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, int dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        public static void EnableBestDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    return;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Windows versions before Creators Update use the older APIs below.
            }
            catch (DllNotFoundException)
            {
            }

            try
            {
                if (SetProcessDpiAwareness(ProcessDpiAwareness.PerMonitorDpiAware) == 0)
                {
                    return;
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (DllNotFoundException)
            {
            }

            try
            {
                SetProcessDPIAware();
            }
            catch
            {
                // DPI setup is best effort on legacy Windows versions.
            }
        }

        public static Rectangle GetExtendedWindowRect(IntPtr hWnd)
        {
            RECT rect;
            if (DwmGetWindowAttribute(hWnd, 9, out rect, Marshal.SizeOf(typeof(RECT))) == 0)
            {
                return rect.ToRectangle();
            }

            return GetWindowRect(hWnd, out rect) ? rect.ToRectangle() : Rectangle.Empty;
        }

        public static Rectangle GetPositioningWindowRect(IntPtr hWnd, Rectangle targetExtendedFrame)
        {
            RECT outerRect;
            if (!GetWindowRect(hWnd, out outerRect))
            {
                return targetExtendedFrame;
            }

            Rectangle outer = outerRect.ToRectangle();
            Rectangle extended = GetExtendedWindowRect(hWnd);
            if (outer.Width <= 0 || outer.Height <= 0 || extended.Width <= 0 || extended.Height <= 0)
            {
                return targetExtendedFrame;
            }

            int leftInset = ClampFrameInset(extended.Left - outer.Left);
            int topInset = ClampFrameInset(extended.Top - outer.Top);
            int rightInset = ClampFrameInset(outer.Right - extended.Right);
            int bottomInset = ClampFrameInset(outer.Bottom - extended.Bottom);
            return Rectangle.FromLTRB(
                targetExtendedFrame.Left - leftInset,
                targetExtendedFrame.Top - topInset,
                targetExtendedFrame.Right + rightInset,
                targetExtendedFrame.Bottom + bottomInset);
        }

        private static int ClampFrameInset(int value)
        {
            return Math.Max(-64, Math.Min(128, value));
        }

        public static void FlushDesktopComposition()
        {
            try
            {
                DwmFlush();
            }
            catch
            {
                // Composition may be unavailable on older or remote sessions.
            }
        }

        public static WINDOWPLACEMENT GetWindowPlacement(IntPtr hWnd)
        {
            WINDOWPLACEMENT placement = new WINDOWPLACEMENT();
            placement.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
            GetWindowPlacement(hWnd, ref placement);
            return placement;
        }

        public static void SetTransitionsDisabled(IntPtr hWnd, bool disabled)
        {
            try
            {
                int value = disabled ? 1 : 0;
                DwmSetWindowAttribute(hWnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref value, Marshal.SizeOf(typeof(int)));
            }
            catch
            {
                // Older or composition-disabled systems can safely ignore this hint.
            }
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

        private enum ProcessDpiAwareness
        {
            DpiUnaware = 0,
            SystemDpiAware = 1,
            PerMonitorDpiAware = 2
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
