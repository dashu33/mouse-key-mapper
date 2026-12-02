using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SideButtonsToRCtrl
{
    static class Program
    {
        private const string AppName = "SideButtonsToRCtrl";
        private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static Mutex appMutex;

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public static bool IsRunAsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static void ReleaseSingleInstanceMutex()
        {
            try
            {
                if (appMutex != null)
                {
                    appMutex.ReleaseMutex();
                    appMutex.Dispose();
                    appMutex = null;
                }
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                try { SetProcessDPIAware(); } catch { }

                bool openSettings = args != null && args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase));

                bool createdNew;
                appMutex = new Mutex(true, "Local\\" + AppName + "_Mutex", out createdNew);
                if (!createdNew)
                {
                    MessageBox.Show("鼠标按键映射已经在运行中，请双击右下角托盘图标打开设置。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    Application.Run(new TrayAppContext(openSettings));
                }
                finally
                {
                    ReleaseSingleInstanceMutex();
                }
            }
            catch (Exception ex)
            {
                try
                {
                    string logPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath) ?? ".", "error.log");
                    System.IO.File.WriteAllText(logPath, DateTime.Now + Environment.NewLine + ex.ToString());
                }
                catch { }
                MessageBox.Show("程序发生错误：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(AppName) as string;
                    return !string.IsNullOrEmpty(val);
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, true))
            {
                if (key == null) return;
                if (enable) key.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                else key.DeleteValue(AppName, false);
            }
        }
    }

    class TrayAppContext : ApplicationContext
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        private readonly NotifyIcon trayIcon;
        private readonly ToolStripMenuItem settingsItem;
        private readonly ToolStripMenuItem enabledItem;
        private readonly ToolStripMenuItem autoStartItem;
        private readonly Icon iconIdle;
        private readonly Icon iconActive;
        private readonly Icon iconPaused;

        private readonly InputEngine engine;
        private readonly OverlayForm overlay;
        private readonly System.Windows.Forms.Timer pulseTimer;

        private AppConfig config;
        private SettingsForm settingsForm;
        private bool visualActive = false;
        private bool isClosing = false;

        public TrayAppContext(bool openSettingsOnStart)
        {
            config = AppConfig.Load();
            var uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            engine = new InputEngine(config, uiSync);
            engine.OverlayUpdated += OnOverlayUpdated;

            overlay = new OverlayForm();

            pulseTimer = new System.Windows.Forms.Timer { Interval = 650 };
            pulseTimer.Tick += (s, e) =>
            {
                if (isClosing) return;
                pulseTimer.Stop();
                if (!engine.IsHolding && !engine.IsCharging)
                {
                    visualActive = false;
                    overlay.HideStatus();
                    UpdateTrayVisual();
                    UpdateSettingsLiveStatus(OverlayStage.Hidden, "", 0, 0);
                }
            };

            iconIdle = CreateDotIcon(Color.FromArgb(46, 134, 222));
            iconActive = CreateDotIcon(Color.FromArgb(231, 76, 60));
            iconPaused = CreateDotIcon(Color.FromArgb(149, 165, 166));

            settingsItem = new ToolStripMenuItem("映射设置...");
            settingsItem.Font = new Font(settingsItem.Font, FontStyle.Bold);
            settingsItem.Click += (s, e) => OpenSettings();

            enabledItem = new ToolStripMenuItem("启用映射")
            {
                Checked = true,
                CheckOnClick = true
            };
            enabledItem.CheckedChanged += (s, e) =>
            {
                if (isClosing) return;
                engine.Enabled = enabledItem.Checked;
                if (!engine.Enabled)
                {
                    pulseTimer.Stop();
                    visualActive = false;
                    overlay.HideStatus();
                }
                UpdateTrayVisual();
            };

            autoStartItem = new ToolStripMenuItem("开机自动启动")
            {
                Checked = Program.IsAutoStartEnabled(),
                CheckOnClick = true
            };
            autoStartItem.CheckedChanged += (s, e) =>
            {
                if (isClosing) return;
                try { Program.SetAutoStart(autoStartItem.Checked); }
                catch (Exception ex) { MessageBox.Show("设置开机自启失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };

            var openFolderItem = new ToolStripMenuItem("打开所在文件夹");
            openFolderItem.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + Application.ExecutablePath + "\""); } catch { }
            };

            var adminItem = new ToolStripMenuItem(Program.IsRunAsAdmin() ? "当前已是管理员权限" : "以管理员身份重启")
            {
                Enabled = !Program.IsRunAsAdmin()
            };
            adminItem.Click += (s, e) => RestartAsAdmin();

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += (s, e) => ExitApp();

            var menu = new ContextMenuStrip();
            menu.Items.Add(settingsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(enabledItem);
            menu.Items.Add(autoStartItem);
            menu.Items.Add(adminItem);
            menu.Items.Add(openFolderItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            trayIcon = new NotifyIcon
            {
                Icon = iconIdle,
                ContextMenuStrip = menu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => OpenSettings();

            UpdateTrayVisual();
            Application.ApplicationExit += (s, e) => Cleanup();

            if (openSettingsOnStart)
            {
                OpenSettings();
            }
        }

        private void RestartAsAdmin()
        {
            try
            {
                Cleanup();
                Program.ReleaseSingleInstanceMutex();
                var psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                ExitThread();
            }
            catch (Exception ex)
            {
                MessageBox.Show("以管理员身份启动取消或失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                ExitThread();
            }
        }

        private void OnOverlayUpdated(OverlayStage stage, string keyLabel, double elapsedSec, double thresholdSec)
        {
            if (isClosing) return;
            pulseTimer.Stop();

            if (stage == OverlayStage.Hidden)
            {
                visualActive = false;
                overlay.HideStatus();
            }
            else
            {
                visualActive = (stage == OverlayStage.Holding || stage == OverlayStage.Triggered);
                if (config.ShowOverlay)
                {
                    overlay.UpdateOverlay(stage, keyLabel, elapsedSec, thresholdSec);
                }
                if (stage == OverlayStage.Triggered)
                {
                    pulseTimer.Start();
                }
            }

            UpdateTrayVisual();
            UpdateSettingsLiveStatus(stage, keyLabel, elapsedSec, thresholdSec);
        }

        private void UpdateSettingsLiveStatus(OverlayStage stage, string keyLabel, double elapsedSec, double thresholdSec)
        {
            if (isClosing || settingsForm == null || settingsForm.IsDisposed) return;
            if (stage == OverlayStage.Charging)
            {
                double remain = Math.Max(0.0, thresholdSec - elapsedSec);
                settingsForm.SetLiveStatus("再按 " + remain.ToString("0.0", CultureInfo.InvariantCulture) + "s → 按下 " + keyLabel, false);
            }
            else if (stage == OverlayStage.Holding)
            {
                settingsForm.SetLiveStatus("已按住 " + elapsedSec.ToString("0.0", CultureInfo.InvariantCulture) + "s · 正在按下 " + keyLabel, true);
            }
            else if (stage == OverlayStage.Triggered)
            {
                settingsForm.SetLiveStatus("已按下 " + keyLabel, true);
            }
            else
            {
                settingsForm.SetLiveStatus("点击格子直接按鼠标/键盘录入 · 自动保存", false);
            }
        }

        private void OpenSettings()
        {
            if (isClosing) return;
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.WindowState = FormWindowState.Normal;
                settingsForm.Activate();
                settingsForm.BringToFront();
                return;
            }

            settingsForm = new SettingsForm(config, Program.IsAutoStartEnabled(), engine, ApplyNewConfig);
            if (Program.IsRunAsAdmin()) settingsForm.Text = "鼠标按键映射 [管理员]";
            settingsForm.FormClosed += (s, e) => { settingsForm = null; };
            settingsForm.Show();
            settingsForm.Activate();
        }

        private void ApplyNewConfig(AppConfig newCfg, bool autoStart)
        {
            if (isClosing) return;
            config = newCfg.Clone();
            try { config.Save(); } catch { }
            engine.UpdateConfig(config);

            try
            {
                Program.SetAutoStart(autoStart);
                autoStartItem.Checked = autoStart;
            }
            catch { }

            if (!config.ShowOverlay) overlay.HideStatus();
            UpdateTrayVisual();
        }

        private void UpdateTrayVisual()
        {
            if (isClosing || trayIcon == null) return;
            try
            {
                int activeCount = config.Rules.Count(r => r.IsActive);
                string status;
                if (!engine.Enabled)
                {
                    trayIcon.Icon = iconPaused;
                    status = "已暂停";
                }
                else if (visualActive)
                {
                    trayIcon.Icon = iconActive;
                    status = "触发中";
                }
                else
                {
                    trayIcon.Icon = iconIdle;
                    status = activeCount + " 条映射生效中";
                }
                string prefix = Program.IsRunAsAdmin() ? "鼠标按键映射[管理员]" : "鼠标按键映射";
                string tip = prefix + " (" + status + ")";
                trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            catch { }
        }

        private static Icon CreateDotIcon(Color color)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var brush = new SolidBrush(color))
                {
                    g.FillEllipse(brush, 3, 3, 26, 26);
                }
                using (var pen = new Pen(Color.White, 2.5f))
                {
                    g.DrawEllipse(pen, 10, 8, 12, 12);
                    g.DrawLine(pen, 16, 20, 16, 25);
                    g.DrawLine(pen, 12, 25, 20, 25);
                }
                IntPtr hIcon = bmp.GetHicon();
                Icon icon = (Icon)Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return icon;
            }
        }

        private void ExitApp()
        {
            Cleanup();
            ExitThread();
        }

        private void Cleanup()
        {
            if (isClosing) return;
            isClosing = true;
            try { engine.OverlayUpdated -= OnOverlayUpdated; } catch { }
            try { pulseTimer.Stop(); pulseTimer.Dispose(); } catch { }
            try { engine.Dispose(); } catch { }
            try { overlay.HideStatus(); overlay.Dispose(); } catch { }
            if (trayIcon != null)
            {
                try { trayIcon.Visible = false; trayIcon.Dispose(); } catch { }
            }
        }
    }
}
