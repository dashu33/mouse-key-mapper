using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SideButtonsToRCtrl
{
    public class SettingsForm : Form
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int XBUTTON1 = 0x0001;
        private const int XBUTTON2 = 0x0002;

        private const int RecDoubleClickWaitMs = 360;
        private const int RecLongPressMinMs = 450;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private class RowControls
        {
            public CheckBox ChkEnable;
            public Button BtnMouse;
            public Button BtnKey;
            public ComboBox CmbMode;
            public Button BtnClear;
        }

        private readonly InputEngine engine;
        private readonly Action<AppConfig, bool> onApply;
        private readonly AppConfig config;
        private readonly RowControls[] rows = new RowControls[AppConfig.RuleCount];

        private CheckBox chkAutoStart;
        private CheckBox chkShowOverlay;
        private Label lblStatus;

        // Recording state
        private int recRowIndex = -1;
        private bool recIsMouse = false;
        private IntPtr kbHookId = IntPtr.Zero;
        private IntPtr msHookId = IntPtr.Zero;
        private HookProc kbHookProc;
        private HookProc msHookProc;

        private readonly List<ushort> recKbMods = new List<ushort>();
        private readonly HashSet<MouseBtn> recMouseDown = new HashSet<MouseBtn>();
        private readonly List<MouseBtn> recMouseCaptured = new List<MouseBtn>();
        private readonly Stopwatch recHoldWatch = new Stopwatch();
        private readonly System.Windows.Forms.Timer recHoldUiTimer;
        private readonly System.Windows.Forms.Timer recDoubleWaitTimer;
        private MouseBtn? recWaitingSecondBtn = null;
        private bool recConfirmedDouble = false;

        private static readonly Color BgWindow = Color.FromArgb(247, 248, 250);
        private static readonly Color BgCell = Color.White;
        private static readonly Color BgRecording = Color.FromArgb(255, 244, 214);
        private static readonly Color BorderNormal = Color.FromArgb(210, 215, 222);
        private static readonly Color BorderRecording = Color.FromArgb(230, 145, 30);
        private static readonly Color TextNormal = Color.FromArgb(32, 36, 42);
        private static readonly Color TextPlaceholder = Color.FromArgb(150, 158, 168);

        public SettingsForm(AppConfig currentConfig, bool autoStartEnabled, InputEngine inputEngine, Action<AppConfig, bool> applyCallback)
        {
            config = currentConfig.Clone();
            engine = inputEngine;
            onApply = applyCallback;

            recHoldUiTimer = new System.Windows.Forms.Timer { Interval = 50 };
            recHoldUiTimer.Tick += OnRecHoldUiTick;

            recDoubleWaitTimer = new System.Windows.Forms.Timer { Interval = RecDoubleClickWaitMs };
            recDoubleWaitTimer.Tick += OnRecDoubleWaitTimeout;

            Text = "鼠标按键映射";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = BgWindow;
            ClientSize = new Size(632, 304);

            BuildUI(autoStartEnabled);
            RefreshAllRows();
        }

        private void BuildUI(bool autoStartEnabled)
        {
            var hdrFont = new Font("Microsoft YaHei UI", 8.5f);
            var hdrColor = Color.FromArgb(110, 118, 128);

            Controls.Add(new Label { Text = "映射", Font = hdrFont, ForeColor = hdrColor, Location = new Point(42, 14), AutoSize = true });
            Controls.Add(new Label { Text = "鼠标按键（单按 / 双击 / 长按 / 双键）", Font = hdrFont, ForeColor = hdrColor, Location = new Point(98, 14), AutoSize = true });
            Controls.Add(new Label { Text = "键盘按键（点击后直接按键盘）", Font = hdrFont, ForeColor = hdrColor, Location = new Point(324, 14), AutoSize = true });
            Controls.Add(new Label { Text = "模式", Font = hdrFont, ForeColor = hdrColor, Location = new Point(522, 14), AutoSize = true });

            int y = 38;
            int rowStep = 40;

            for (int i = 0; i < AppConfig.RuleCount; i++)
            {
                int rowIdx = i;
                var rc = new RowControls();

                rc.ChkEnable = new CheckBox
                {
                    Location = new Point(18, y + 7),
                    Size = new Size(18, 18),
                    Checked = config.Rules[i].Enabled
                };
                rc.ChkEnable.CheckedChanged += (s, e) =>
                {
                    config.Rules[rowIdx].Enabled = rc.ChkEnable.Checked;
                    SaveAndApply("已更新映射 " + (rowIdx + 1) + (rc.ChkEnable.Checked ? "（启用）" : "（停用）"));
                };
                Controls.Add(rc.ChkEnable);

                Controls.Add(new Label
                {
                    Text = "映射 " + (i + 1),
                    Location = new Point(40, y + 6),
                    Size = new Size(52, 20),
                    ForeColor = Color.FromArgb(65, 72, 82)
                });

                rc.BtnMouse = CreateCaptureButton(new Point(98, y), new Size(196, 30));
                rc.BtnMouse.MouseUp += (s, e) =>
                {
                    if (e.Button != MouseButtons.Left) return;
                    if (recRowIndex == rowIdx && recIsMouse) StopRecording(false);
                    else StartMouseRecording(rowIdx);
                };
                Controls.Add(rc.BtnMouse);

                Controls.Add(new Label
                {
                    Text = "→",
                    Location = new Point(298, y + 5),
                    Size = new Size(22, 20),
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.FromArgb(130, 138, 148)
                });

                rc.BtnKey = CreateCaptureButton(new Point(324, y), new Size(186, 30));
                rc.BtnKey.Click += (s, e) =>
                {
                    if (recRowIndex == rowIdx && !recIsMouse) StopRecording(false);
                    else StartKeyboardRecording(rowIdx);
                };
                Controls.Add(rc.BtnKey);

                rc.CmbMode = new ComboBox
                {
                    Location = new Point(518, y + 2),
                    Width = 62,
                    DropDownStyle = ComboBoxStyle.DropDownList
                };
                rc.CmbMode.Items.AddRange(new object[] { "按住", "点击" });
                rc.CmbMode.SelectedIndex = (int)config.Rules[i].Action;
                rc.CmbMode.SelectedIndexChanged += (s, e) =>
                {
                    config.Rules[rowIdx].Action = (ActionMode)rc.CmbMode.SelectedIndex;
                    SaveAndApply("映射 " + (rowIdx + 1) + " 模式已改为：" + rc.CmbMode.Text);
                };
                Controls.Add(rc.CmbMode);

                rc.BtnClear = new Button
                {
                    Text = "×",
                    Location = new Point(586, y + 1),
                    Size = new Size(28, 28),
                    FlatStyle = FlatStyle.Flat,
                    BackColor = Color.White,
                    ForeColor = Color.FromArgb(140, 148, 158),
                    Cursor = Cursors.Hand
                };
                rc.BtnClear.FlatAppearance.BorderColor = BorderNormal;
                rc.BtnClear.Click += (s, e) =>
                {
                    StopRecording(false);
                    config.Rules[rowIdx].Trigger = new MouseBtn[0];
                    config.Rules[rowIdx].ClickCount = 1;
                    config.Rules[rowIdx].HoldMs = 0;
                    config.Rules[rowIdx].TargetKeys = new ushort[0];
                    RefreshRow(rowIdx);
                    SaveAndApply("已清空映射 " + (rowIdx + 1));
                };
                Controls.Add(rc.BtnClear);

                rows[i] = rc;
                y += rowStep;
            }

            Controls.Add(new Label
            {
                BorderStyle = BorderStyle.Fixed3D,
                Location = new Point(18, y + 4),
                Size = new Size(596, 2)
            });

            int bottomY = y + 16;

            chkAutoStart = new CheckBox
            {
                Text = "开机自启",
                Location = new Point(18, bottomY + 3),
                AutoSize = true,
                Checked = autoStartEnabled
            };
            chkAutoStart.CheckedChanged += (s, e) => SaveAndApply(chkAutoStart.Checked ? "已开启开机自启" : "已关闭开机自启");
            Controls.Add(chkAutoStart);

            chkShowOverlay = new CheckBox
            {
                Text = "悬浮提示",
                Location = new Point(106, bottomY + 3),
                AutoSize = true,
                Checked = config.ShowOverlay
            };
            chkShowOverlay.CheckedChanged += (s, e) =>
            {
                config.ShowOverlay = chkShowOverlay.Checked;
                SaveAndApply(config.ShowOverlay ? "已开启悬浮提示" : "已关闭悬浮提示");
            };
            Controls.Add(chkShowOverlay);

            var btnFolder = new Button
            {
                Text = "打开目录",
                Location = new Point(196, bottomY),
                Size = new Size(78, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnFolder.FlatAppearance.BorderColor = BorderNormal;
            btnFolder.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + Application.ExecutablePath + "\""); } catch { }
            };
            Controls.Add(btnFolder);

            lblStatus = new Label
            {
                Text = "点击格子直接按鼠标/键盘录入 · 自动保存",
                Location = new Point(284, bottomY + 3),
                Size = new Size(330, 22),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Color.FromArgb(100, 110, 122),
                Font = new Font("Microsoft YaHei UI", 8.5f)
            };
            Controls.Add(lblStatus);
        }

        private static Button CreateCaptureButton(Point loc, Size size)
        {
            var btn = new Button
            {
                Location = loc,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCell,
                ForeColor = TextNormal,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = BorderNormal;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(240, 245, 252);
            return btn;
        }

        private void RefreshAllRows()
        {
            for (int i = 0; i < AppConfig.RuleCount; i++) RefreshRow(i);
        }

        private void RefreshRow(int i)
        {
            var r = config.Rules[i];
            var rc = rows[i];

            bool hasTrigger = r.Trigger != null && r.Trigger.Length > 0;
            rc.BtnMouse.Text = KeyHelper.FormatMouseTrigger(r.Trigger, r.ClickCount, r.HoldMs);
            rc.BtnMouse.ForeColor = hasTrigger ? TextNormal : TextPlaceholder;
            rc.BtnMouse.BackColor = BgCell;
            rc.BtnMouse.FlatAppearance.BorderColor = BorderNormal;

            bool hasKey = r.TargetKeys != null && r.TargetKeys.Length > 0;
            rc.BtnKey.Text = KeyHelper.FormatKeys(r.TargetKeys);
            rc.BtnKey.ForeColor = hasKey ? TextNormal : TextPlaceholder;
            rc.BtnKey.BackColor = BgCell;
            rc.BtnKey.FlatAppearance.BorderColor = BorderNormal;

            if (rc.CmbMode.SelectedIndex != (int)r.Action)
            {
                rc.CmbMode.SelectedIndex = (int)r.Action;
            }
        }

        public void SetLiveStatus(string text, bool active)
        {
            if (IsDisposed || !IsHandleCreated || recRowIndex >= 0) return;
            lblStatus.Text = text;
            lblStatus.ForeColor = active ? Color.FromArgb(214, 48, 49) : Color.FromArgb(100, 110, 122);
        }

        private void SaveAndApply(string statusMsg)
        {
            onApply(config.Clone(), chkAutoStart.Checked);
            lblStatus.Text = statusMsg;
            lblStatus.ForeColor = Color.FromArgb(46, 134, 222);
        }

        private static int SnapHoldMs(long elapsedMs)
        {
            if (elapsedMs < RecLongPressMinMs) return 0;
            if (elapsedMs < 900) return 500;
            if (elapsedMs < 1400) return 1000;
            if (elapsedMs < 1900) return 1500;
            return 2000;
        }

        // ==================== MOUSE RECORDING ====================

        private void StartMouseRecording(int rowIdx)
        {
            StopRecording(false);
            recRowIndex = rowIdx;
            recIsMouse = true;
            recMouseDown.Clear();
            recMouseCaptured.Clear();
            recWaitingSecondBtn = null;
            recConfirmedDouble = false;
            recHoldWatch.Reset();
            engine.SuspendedForRecording = true;

            var btn = rows[rowIdx].BtnMouse;
            btn.Text = "请按鼠标键... (单按/双击/长按/双键)";
            btn.BackColor = BgRecording;
            btn.ForeColor = Color.FromArgb(160, 90, 0);
            btn.FlatAppearance.BorderColor = BorderRecording;

            lblStatus.Text = "按一下=单按 | 连按两下=双击 | 按住≥0.5s=长按 | 同按两键=组合";
            lblStatus.ForeColor = Color.FromArgb(180, 100, 0);

            InstallRecordingHooks(true, true);
        }

        private void OnRecHoldUiTick(object sender, EventArgs e)
        {
            if (recRowIndex < 0 || !recIsMouse || recMouseCaptured.Count != 1 || recConfirmedDouble)
            {
                recHoldUiTimer.Stop();
                return;
            }
            MouseBtn b = recMouseCaptured[0];
            if (b == MouseBtn.Left) return;

            int snapped = SnapHoldMs(recHoldWatch.ElapsedMilliseconds);
            if (snapped > 0)
            {
                rows[recRowIndex].BtnMouse.Text = KeyHelper.FormatMouseTrigger(new[] { b }, 1, snapped) + " ...";
            }
        }

        private void OnRecDoubleWaitTimeout(object sender, EventArgs e)
        {
            recDoubleWaitTimer.Stop();
            if (recRowIndex < 0 || !recIsMouse || !recWaitingSecondBtn.HasValue) return;
            int targetRow = recRowIndex;
            MouseBtn b = recWaitingSecondBtn.Value;
            CommitMouseRecording(targetRow, new[] { b }, 1, 0);
        }

        private IntPtr MouseRecCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && recRowIndex >= 0 && recIsMouse)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP ||
                    msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP ||
                    msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP ||
                    msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP ||
                    msg == WM_MOUSEWHEEL)
                {
                    var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));

                    if (msg == WM_MOUSEWHEEL)
                    {
                        short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        if (delta != 0)
                        {
                            recDoubleWaitTimer.Stop();
                            recHoldUiTimer.Stop();
                            MouseBtn wb = delta > 0 ? MouseBtn.WheelUp : MouseBtn.WheelDown;
                            if (!recMouseCaptured.Contains(wb) && recMouseCaptured.Count < 2)
                                recMouseCaptured.Add(wb);
                            var committed = KeyHelper.NormalizeMouseButtons(recMouseCaptured);
                            int targetRow = recRowIndex;
                            BeginInvoke((Action)(() => CommitMouseRecording(targetRow, committed, 1, 0)));
                        }
                        return (IntPtr)1;
                    }

                    MouseBtn btn;
                    bool isDown;
                    if (TryParseMouse(msg, info.mouseData, out btn, out isDown))
                    {
                        if (isDown)
                        {
                            // Case 1: Waiting for possible 2nd click of a double-click
                            if (recWaitingSecondBtn.HasValue)
                            {
                                recDoubleWaitTimer.Stop();
                                if (recWaitingSecondBtn.Value == btn)
                                {
                                    recWaitingSecondBtn = null;
                                    recConfirmedDouble = true;
                                    recMouseDown.Add(btn);
                                    int targetRow = recRowIndex;
                                    string txt = KeyHelper.FormatMouseTrigger(new[] { btn }, 2, 0);
                                    BeginInvoke((Action)(() =>
                                    {
                                        if (recRowIndex == targetRow && recIsMouse)
                                            rows[targetRow].BtnMouse.Text = txt;
                                    }));
                                    return (IntPtr)1;
                                }
                                else
                                {
                                    // Different button pressed during wait -> commit previous single click
                                    int targetRow = recRowIndex;
                                    MouseBtn prev = recWaitingSecondBtn.Value;
                                    recWaitingSecondBtn = null;
                                    BeginInvoke((Action)(() => CommitMouseRecording(targetRow, new[] { prev }, 1, 0)));
                                    return (IntPtr)1;
                                }
                            }

                            recMouseDown.Add(btn);
                            if (!recMouseCaptured.Contains(btn) && recMouseCaptured.Count < 2)
                            {
                                recMouseCaptured.Add(btn);
                                if (recMouseCaptured.Count == 1)
                                {
                                    recHoldWatch.Restart();
                                    recHoldUiTimer.Start();
                                }
                                else
                                {
                                    // 2-button chord: stop long-press watch
                                    recHoldWatch.Reset();
                                    recHoldUiTimer.Stop();
                                }

                                string preview = KeyHelper.FormatMouseTrigger(KeyHelper.NormalizeMouseButtons(recMouseCaptured), 1, 0);
                                int targetRow = recRowIndex;
                                BeginInvoke((Action)(() =>
                                {
                                    if (recRowIndex == targetRow && recIsMouse)
                                        rows[targetRow].BtnMouse.Text = preview + " ...";
                                }));
                            }
                            return (IntPtr)1;
                        }
                        else
                        {
                            bool hadBtn = recMouseDown.Remove(btn);
                            if (hadBtn && recMouseDown.Count == 0 && recMouseCaptured.Count > 0)
                            {
                                recHoldUiTimer.Stop();
                                int targetRow = recRowIndex;

                                // Confirmed double-click finished
                                if (recConfirmedDouble)
                                {
                                    MouseBtn dblBtn = recMouseCaptured[0];
                                    BeginInvoke((Action)(() => CommitMouseRecording(targetRow, new[] { dblBtn }, 2, 0)));
                                    return (IntPtr)1;
                                }

                                // 2-button chord finished
                                if (recMouseCaptured.Count == 2)
                                {
                                    var committed = KeyHelper.NormalizeMouseButtons(recMouseCaptured);
                                    BeginInvoke((Action)(() => CommitMouseRecording(targetRow, committed, 1, 0)));
                                    return (IntPtr)1;
                                }

                                // Single button released
                                MouseBtn singleBtn = recMouseCaptured[0];

                                // Reject Left alone immediately (no delay)
                                if (singleBtn == MouseBtn.Left)
                                {
                                    BeginInvoke((Action)(() => CommitMouseRecording(targetRow, new[] { MouseBtn.Left }, 1, 0)));
                                    return (IntPtr)1;
                                }

                                // Check if held long enough to be a Long-Press
                                int holdMs = SnapHoldMs(recHoldWatch.ElapsedMilliseconds);
                                recHoldWatch.Reset();
                                if (holdMs > 0)
                                {
                                    BeginInvoke((Action)(() => CommitMouseRecording(targetRow, new[] { singleBtn }, 1, holdMs)));
                                    return (IntPtr)1;
                                }

                                // Otherwise wait briefly to see if user taps a 2nd time for Double-Click
                                recWaitingSecondBtn = singleBtn;
                                recDoubleWaitTimer.Stop();
                                recDoubleWaitTimer.Start();
                                string waitTxt = KeyHelper.FormatMouseBtn(singleBtn) + " (再按一次录双击...)";
                                BeginInvoke((Action)(() =>
                                {
                                    if (recRowIndex == targetRow && recIsMouse)
                                        rows[targetRow].BtnMouse.Text = waitTxt;
                                }));
                            }
                            return (IntPtr)1;
                        }
                    }
                }
            }
            return CallNextHookEx(msHookId, nCode, wParam, lParam);
        }

        private void CommitMouseRecording(int rowIdx, MouseBtn[] btns, int clickCount, int holdMs)
        {
            StopRecording(false);
            if (btns.Length == 1 && btns[0] == MouseBtn.Left)
            {
                RefreshRow(rowIdx);
                lblStatus.Text = "不能单独映射左键（可先按右键/侧键再按左键）";
                lblStatus.ForeColor = Color.FromArgb(214, 48, 49);
                return;
            }

            var rule = config.Rules[rowIdx];
            bool wasEmpty = (rule.Trigger == null || rule.Trigger.Length == 0);
            rule.Trigger = btns;
            rule.ClickCount = (btns.Length == 1 && holdMs == 0 && clickCount == 2) ? 2 : 1;
            rule.HoldMs = (btns.Length == 1 && holdMs > 0) ? holdMs : 0;

            // Smart default mode when recording onto a fresh row:
            // Double-click defaults to Tap (点击); 2-button chord defaults to Hold (按住)
            if (wasEmpty && rule.IsDoubleClick)
            {
                rule.Action = ActionMode.Tap;
            }

            RefreshRow(rowIdx);
            SaveAndApply("映射 " + (rowIdx + 1) + " 已设为：" + KeyHelper.FormatMouseTrigger(rule.Trigger, rule.ClickCount, rule.HoldMs));
        }

        // ==================== KEYBOARD RECORDING ====================

        private void StartKeyboardRecording(int rowIdx)
        {
            StopRecording(false);
            recRowIndex = rowIdx;
            recIsMouse = false;
            recKbMods.Clear();
            engine.SuspendedForRecording = true;

            var btn = rows[rowIdx].BtnKey;
            btn.Text = "请按键盘键... (Esc取消)";
            btn.BackColor = BgRecording;
            btn.ForeColor = Color.FromArgb(160, 90, 0);
            btn.FlatAppearance.BorderColor = BorderRecording;

            lblStatus.Text = "直接按下目标键盘键或组合键，按 Esc 取消";
            lblStatus.ForeColor = Color.FromArgb(180, 100, 0);

            InstallRecordingHooks(false, true);
        }

        private IntPtr KeyboardRecCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && recRowIndex >= 0)
            {
                int msg = wParam.ToInt32();
                var kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                ushort vk = (ushort)kb.vkCode;

                if (recIsMouse)
                {
                    if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) && vk == 0x1B)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            StopRecording(false);
                            lblStatus.Text = "已取消录制";
                            lblStatus.ForeColor = Color.FromArgb(100, 110, 122);
                        }));
                        return (IntPtr)1;
                    }
                    return CallNextHookEx(kbHookId, nCode, wParam, lParam);
                }

                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    if (vk == 0x1B && recKbMods.Count == 0)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            StopRecording(false);
                            lblStatus.Text = "已取消录制";
                            lblStatus.ForeColor = Color.FromArgb(100, 110, 122);
                        }));
                        return (IntPtr)1;
                    }

                    if (KeyHelper.IsModifierVk(vk))
                    {
                        if (!recKbMods.Contains(vk)) recKbMods.Add(vk);
                        string preview = KeyHelper.FormatKeys(recKbMods.ToArray());
                        int targetRow = recRowIndex;
                        BeginInvoke((Action)(() =>
                        {
                            if (recRowIndex == targetRow && !recIsMouse)
                                rows[targetRow].BtnKey.Text = preview + " ...";
                        }));
                        return (IntPtr)1;
                    }
                    else
                    {
                        var combo = new List<ushort>(recKbMods);
                        combo.Add(vk);
                        var committed = combo.ToArray();
                        int targetRow = recRowIndex;
                        BeginInvoke((Action)(() => CommitKeyboardRecording(targetRow, committed)));
                        return (IntPtr)1;
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    if (KeyHelper.IsModifierVk(vk) && recKbMods.Count > 0)
                    {
                        var committed = recKbMods.ToArray();
                        int targetRow = recRowIndex;
                        BeginInvoke((Action)(() => CommitKeyboardRecording(targetRow, committed)));
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(kbHookId, nCode, wParam, lParam);
        }

        private void CommitKeyboardRecording(int rowIdx, ushort[] keys)
        {
            StopRecording(false);
            config.Rules[rowIdx].TargetKeys = keys;
            RefreshRow(rowIdx);
            SaveAndApply("映射 " + (rowIdx + 1) + " 目标键已设为：" + KeyHelper.FormatKeys(keys));
        }

        // ==================== HOOK LIFECYCLE ====================

        private void InstallRecordingHooks(bool needMouse, bool needKeyboard)
        {
            using (var curProcess = Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                IntPtr hMod = GetModuleHandle(curModule.ModuleName);
                if (needMouse && msHookId == IntPtr.Zero)
                {
                    msHookProc = MouseRecCallback;
                    msHookId = SetWindowsHookEx(WH_MOUSE_LL, msHookProc, hMod, 0);
                }
                if (needKeyboard && kbHookId == IntPtr.Zero)
                {
                    kbHookProc = KeyboardRecCallback;
                    kbHookId = SetWindowsHookEx(WH_KEYBOARD_LL, kbHookProc, hMod, 0);
                }
            }
        }

        private void StopRecording(bool silent)
        {
            int prevRow = recRowIndex;
            recRowIndex = -1;
            recIsMouse = false;
            recKbMods.Clear();
            recMouseDown.Clear();
            recMouseCaptured.Clear();
            recWaitingSecondBtn = null;
            recConfirmedDouble = false;
            recHoldWatch.Reset();
            recHoldUiTimer.Stop();
            recDoubleWaitTimer.Stop();

            if (msHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(msHookId);
                msHookId = IntPtr.Zero;
            }
            if (kbHookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(kbHookId);
                kbHookId = IntPtr.Zero;
            }
            engine.SuspendedForRecording = false;

            if (!silent && prevRow >= 0 && prevRow < AppConfig.RuleCount)
            {
                RefreshRow(prevRow);
            }
        }

        private static bool TryParseMouse(int msg, uint mouseData, out MouseBtn btn, out bool isDown)
        {
            btn = MouseBtn.Left;
            isDown = false;
            switch (msg)
            {
                case WM_LBUTTONDOWN: btn = MouseBtn.Left; isDown = true; return true;
                case WM_LBUTTONUP: btn = MouseBtn.Left; isDown = false; return true;
                case WM_RBUTTONDOWN: btn = MouseBtn.Right; isDown = true; return true;
                case WM_RBUTTONUP: btn = MouseBtn.Right; isDown = false; return true;
                case WM_MBUTTONDOWN: btn = MouseBtn.Middle; isDown = true; return true;
                case WM_MBUTTONUP: btn = MouseBtn.Middle; isDown = false; return true;
                case WM_XBUTTONDOWN:
                case WM_XBUTTONUP:
                    int xb = (int)((mouseData >> 16) & 0xFFFF);
                    if (xb == XBUTTON1) { btn = MouseBtn.X1; isDown = (msg == WM_XBUTTONDOWN); return true; }
                    if (xb == XBUTTON2) { btn = MouseBtn.X2; isDown = (msg == WM_XBUTTONDOWN); return true; }
                    return false;
                default:
                    return false;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopRecording(true);
            recHoldUiTimer.Dispose();
            recDoubleWaitTimer.Dispose();
            base.OnFormClosing(e);
        }
    }
}
