using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SideButtonsToRCtrl
{
    static class Program
    {
        private const string AppName = "SideButtonsToRCtrl";
        private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                try { SetProcessDPIAware(); } catch { }

                bool openSettings = args != null && args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase));

                bool createdNew;
                using (var mutex = new Mutex(true, "Local\\" + AppName + "_Mutex", out createdNew))
                {
                    if (!createdNew)
                    {
                        MessageBox.Show("鼠标按键映射已经在运行中，请双击右下角托盘图标打开设置。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }

                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    Application.Run(new TrayAppContext(openSettings));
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

        public TrayAppContext(bool openSettingsOnStart)
        {
            config = AppConfig.Load();
            var uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            engine = new InputEngine(config, uiSync);
            engine.ActiveStateChanged += OnEngineStateChanged;

            overlay = new OverlayForm();

            pulseTimer = new System.Windows.Forms.Timer { Interval = 650 };
            pulseTimer.Tick += (s, e) =>
            {
                pulseTimer.Stop();
                if (!engine.IsHolding)
                {
                    visualActive = false;
                    overlay.HideStatus();
                    UpdateTrayVisual();
                    UpdateSettingsLiveStatus(false, false, "");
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
                engine.Enabled = enabledItem.Checked;
                if (!engine.Enabled)
                {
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
                try { Program.SetAutoStart(autoStartItem.Checked); }
                catch (Exception ex) { MessageBox.Show("设置开机自启失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };

            var openFolderItem = new ToolStripMenuItem("打开所在文件夹");
            openFolderItem.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + Application.ExecutablePath + "\""); } catch { }
            };

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += (s, e) => ExitApp();

            var menu = new ContextMenuStrip();
            menu.Items.Add(settingsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(enabledItem);
            menu.Items.Add(autoStartItem);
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

        private void OnEngineStateChanged(bool active, bool isTogglePulse, string keyLabel)
        {
            pulseTimer.Stop();
            visualActive = active;

            if (active)
            {
                if (config.ShowOverlay)
                {
                    string prefix = isTogglePulse ? "已触发 · " : "按住中 · ";
                    overlay.ShowStatus(prefix + keyLabel);
                }
                if (isTogglePulse) pulseTimer.Start();
            }
            else
            {
                overlay.HideStatus();
            }

            UpdateTrayVisual();
            UpdateSettingsLiveStatus(active, isTogglePulse, keyLabel);
        }

        private void UpdateSettingsLiveStatus(bool active, bool isTogglePulse, string keyLabel)
        {
            if (settingsForm == null || settingsForm.IsDisposed) return;
            if (active)
            {
                string msg = isTogglePulse
                    ? ("已发送：" + keyLabel)
                    : ("按住中：" + keyLabel);
                settingsForm.SetLiveStatus(msg, true);
            }
            else
            {
                settingsForm.SetLiveStatus("点击任意格子直接按键录入 · 改完自动保存", false);
            }
        }

        private void OpenSettings()
        {
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.WindowState = FormWindowState.Normal;
                settingsForm.Activate();
                settingsForm.BringToFront();
                return;
            }

            settingsForm = new SettingsForm(config, Program.IsAutoStartEnabled(), engine, ApplyNewConfig);
            settingsForm.FormClosed += (s, e) => { settingsForm = null; };
            settingsForm.Show();
            settingsForm.Activate();
        }

        private void ApplyNewConfig(AppConfig newCfg, bool autoStart)
        {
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
            if (trayIcon == null) return;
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
            string tip = "鼠标按键映射 (" + status + ")";
            trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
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
            try { pulseTimer.Stop(); } catch { }
            try { engine.Dispose(); } catch { }
            try { overlay.HideStatus(); overlay.Dispose(); } catch { }
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
        }
    }
}
