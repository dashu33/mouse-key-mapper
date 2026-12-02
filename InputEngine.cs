using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SideButtonsToRCtrl
{
    public class InputEngine : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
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
        private const uint LLMHF_INJECTED = 0x00000001;

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;

        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_XDOWN = 0x0080;
        private const uint MOUSEEVENTF_XUP = 0x0100;

        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        // Max interval between 1st click release and 2nd click press to count as double-click
        private const int DoubleClickWindowMs = 280;

        private static readonly UIntPtr MAGIC_TAG = new UIntPtr(0x53425243);

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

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
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        private readonly SynchronizationContext uiSync;
        private readonly LowLevelMouseProc hookProc;
        private IntPtr hookId = IntPtr.Zero;

        private AppConfig config;
        private List<MappingRule> activeRules = new List<MappingRule>();
        private bool enabled = true;
        private bool suspendedForRecording = false;

        // Swallowed physical buttons currently held down
        private readonly HashSet<MouseBtn> trackedDown = new HashSet<MouseBtn>();
        // Buttons that already participated in a fired rule during the current gesture
        private readonly HashSet<MouseBtn> consumedInGesture = new HashSet<MouseBtn>();

        // Pending 1st click waiting for possible 2nd click (double-click detection)
        private MouseBtn? pendingDblBtn = null;
        private readonly System.Windows.Forms.Timer pendingDblTimer;

        // Pending long-press detection for a single held button
        private MouseBtn? pendingLongBtn = null;
        private MappingRule pendingLongRule = null;
        private readonly System.Windows.Forms.Timer pendingLongTimer;

        // Currently held rule (for ActionMode.Hold)
        private MappingRule holdingRule = null;
        private ushort[] heldKeys = null;

        // (active, isTogglePulse, label)
        public event Action<bool, bool, string> ActiveStateChanged;

        public bool Enabled
        {
            get { return enabled; }
            set
            {
                if (enabled == value) return;
                enabled = value;
                if (!enabled) ResetAndRelease();
            }
        }

        public bool SuspendedForRecording
        {
            get { return suspendedForRecording; }
            set
            {
                suspendedForRecording = value;
                if (value) ResetAndRelease();
            }
        }

        public bool IsHolding { get { return holdingRule != null; } }

        public InputEngine(AppConfig initialConfig, SynchronizationContext sync)
        {
            uiSync = sync;

            pendingDblTimer = new System.Windows.Forms.Timer { Interval = DoubleClickWindowMs };
            pendingDblTimer.Tick += (s, e) => FlushPendingSingleTap();

            pendingLongTimer = new System.Windows.Forms.Timer { Interval = 500 };
            pendingLongTimer.Tick += (s, e) => OnLongPressElapsed();

            UpdateConfig(initialConfig);
            hookProc = HookCallback;
            InstallHook();
        }

        public void UpdateConfig(AppConfig newConfig)
        {
            ResetAndRelease();
            config = newConfig.Clone();
            activeRules = config.Rules.Where(r => r.IsActive).ToList();
        }

        private void InstallHook()
        {
            if (hookId != IntPtr.Zero) return;
            using (var curProcess = Process.GetCurrentProcess())
            using (var curModule = curProcess.MainModule)
            {
                hookId = SetWindowsHookEx(WH_MOUSE_LL, hookProc, GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private void UninstallHook()
        {
            if (hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hookId);
                hookId = IntPtr.Zero;
            }
        }

        private void CancelPendingDoubleClick()
        {
            pendingDblTimer.Stop();
            pendingDblBtn = null;
        }

        private void CancelPendingLongPress()
        {
            pendingLongTimer.Stop();
            pendingLongBtn = null;
            pendingLongRule = null;
        }

        private void OnLongPressElapsed()
        {
            pendingLongTimer.Stop();
            var rule = pendingLongRule;
            var btn = pendingLongBtn;
            pendingLongRule = null;
            pendingLongBtn = null;

            if (rule == null || !btn.HasValue) return;
            if (!enabled || suspendedForRecording) return;
            if (!trackedDown.Contains(btn.Value) || consumedInGesture.Contains(btn.Value)) return;

            consumedInGesture.Add(btn.Value);
            FireRule(rule);
        }

        private void FlushPendingSingleTap()
        {
            pendingDblTimer.Stop();
            if (!pendingDblBtn.HasValue) return;
            MouseBtn btn = pendingDblBtn.Value;
            pendingDblBtn = null;

            var single = FindSingleRule(btn);
            if (single != null)
            {
                FireSingleTapDeferred(single);
            }
            else
            {
                ReplayNativeClick(btn);
            }
        }

        private void FireSingleTapDeferred(MappingRule single)
        {
            var copy = (ushort[])single.TargetKeys.Clone();
            string label = KeyHelper.FormatKeys(copy);
            uiSync.Post(_ =>
            {
                SendKeysDown(copy);
                SendKeysUp(copy);
            }, null);
            NotifyState(true, true, label);
        }

        public void ResetAndRelease()
        {
            CancelPendingDoubleClick();
            CancelPendingLongPress();
            bool wasHolding = holdingRule != null;
            if (holdingRule != null && heldKeys != null)
            {
                SendKeysUp(heldKeys);
            }
            holdingRule = null;
            heldKeys = null;
            trackedDown.Clear();
            consumedInGesture.Clear();

            if (wasHolding)
            {
                NotifyState(false, false, "");
            }
        }

        private bool IsPartOfAnyChord(MouseBtn btn)
        {
            return activeRules.Any(r => r.Trigger.Length == 2 && r.Trigger.Contains(btn));
        }

        private MappingRule FindSingleRule(MouseBtn btn)
        {
            return activeRules.FirstOrDefault(r => r.Trigger.Length == 1 && r.Trigger[0] == btn && !r.IsDoubleClick && !r.IsLongPress);
        }

        private MappingRule FindDoubleRule(MouseBtn btn)
        {
            return activeRules.FirstOrDefault(r => r.IsDoubleClick && r.Trigger[0] == btn);
        }

        private MappingRule FindLongPressRule(MouseBtn btn)
        {
            return activeRules
                .Where(r => r.IsLongPress && r.Trigger[0] == btn)
                .OrderBy(r => r.HoldMs)
                .FirstOrDefault();
        }

        private MappingRule FindMatchingChord(MouseBtn newlyPressed)
        {
            return activeRules.FirstOrDefault(r =>
                r.Trigger.Length == 2 &&
                r.Trigger.Contains(newlyPressed) &&
                r.Trigger.All(b => b == newlyPressed || trackedDown.Contains(b)));
        }

        private bool ShouldSwallowDown(MouseBtn btn)
        {
            if (btn == MouseBtn.Left)
            {
                return FindMatchingChord(MouseBtn.Left) != null;
            }
            return FindSingleRule(btn) != null ||
                   FindDoubleRule(btn) != null ||
                   FindLongPressRule(btn) != null ||
                   IsPartOfAnyChord(btn);
        }

        private void FireRule(MappingRule rule)
        {
            string label = KeyHelper.FormatKeys(rule.TargetKeys);
            if (rule.Action == ActionMode.Hold && !rule.HasWheel)
            {
                if (holdingRule != null) ReleaseHoldingRule();
                holdingRule = rule;
                heldKeys = (ushort[])rule.TargetKeys.Clone();
                SendKeysDown(heldKeys);
                NotifyState(true, false, label);
            }
            else
            {
                var copy = (ushort[])rule.TargetKeys.Clone();
                uiSync.Post(_ =>
                {
                    SendKeysDown(copy);
                    SendKeysUp(copy);
                }, null);
                NotifyState(true, true, label);
            }
        }

        private void ReleaseHoldingRule()
        {
            if (holdingRule != null)
            {
                var keys = heldKeys;
                holdingRule = null;
                heldKeys = null;
                if (keys != null) SendKeysUp(keys);
                NotifyState(false, false, "");
            }
        }

        private void NotifyState(bool active, bool isTogglePulse, string label)
        {
            var handler = ActiveStateChanged;
            if (handler != null)
            {
                uiSync.Post(_ => handler(active, isTogglePulse, label), null);
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && enabled && !suspendedForRecording && activeRules.Count > 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP ||
                    msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP ||
                    msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP ||
                    msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP ||
                    msg == WM_MOUSEWHEEL)
                {
                    var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if ((info.flags & LLMHF_INJECTED) != 0 || info.dwExtraInfo == MAGIC_TAG)
                    {
                        return CallNextHookEx(hookId, nCode, wParam, lParam);
                    }

                    if (msg == WM_MOUSEWHEEL)
                    {
                        short delta = (short)((info.mouseData >> 16) & 0xFFFF);
                        if (delta != 0)
                        {
                            MouseBtn wheelBtn = delta > 0 ? MouseBtn.WheelUp : MouseBtn.WheelDown;
                            var chordRule = FindMatchingChord(wheelBtn);
                            if (chordRule != null)
                            {
                                CancelPendingDoubleClick();
                                CancelPendingLongPress();
                                foreach (var b in chordRule.Trigger) if (b != wheelBtn) consumedInGesture.Add(b);
                                FireRule(chordRule);
                                return (IntPtr)1;
                            }
                            var singleWheel = FindSingleRule(wheelBtn);
                            if (singleWheel != null)
                            {
                                FireRule(singleWheel);
                                return (IntPtr)1;
                            }
                        }
                        return CallNextHookEx(hookId, nCode, wParam, lParam);
                    }

                    MouseBtn btn;
                    bool isDown;
                    if (!TryParseMouseEvent(msg, info.mouseData, out btn, out isDown))
                    {
                        return CallNextHookEx(hookId, nCode, wParam, lParam);
                    }

                    if (isDown)
                    {
                        if (pendingDblBtn.HasValue && pendingDblBtn.Value != btn)
                        {
                            FlushPendingSingleTap();
                        }

                        if (!ShouldSwallowDown(btn))
                        {
                            return CallNextHookEx(hookId, nCode, wParam, lParam);
                        }

                        trackedDown.Add(btn);

                        // Priority 1: Check 2-button chord match
                        var chord = FindMatchingChord(btn);
                        if (chord != null)
                        {
                            CancelPendingDoubleClick();
                            CancelPendingLongPress();
                            foreach (var b in chord.Trigger) consumedInGesture.Add(b);
                            FireRule(chord);
                            return (IntPtr)1;
                        }

                        // Priority 2: Check 2nd click of a double-click rule
                        if (pendingDblBtn.HasValue && pendingDblBtn.Value == btn)
                        {
                            CancelPendingDoubleClick();
                            CancelPendingLongPress();
                            var dblRule = FindDoubleRule(btn);
                            if (dblRule != null)
                            {
                                consumedInGesture.Add(btn);
                                FireRule(dblRule);
                                return (IntPtr)1;
                            }
                        }

                        // Priority 3: Start long-press timer if this button has a long-press rule
                        var longRule = FindLongPressRule(btn);
                        if (longRule != null)
                        {
                            CancelPendingLongPress();
                            pendingLongBtn = btn;
                            pendingLongRule = longRule;
                            pendingLongTimer.Interval = Math.Max(300, longRule.HoldMs);
                            pendingLongTimer.Start();
                            return (IntPtr)1;
                        }

                        // Priority 4: If NOT part of chord, double-click, or long-press, fire 1-button rule immediately
                        if (!IsPartOfAnyChord(btn) && FindDoubleRule(btn) == null)
                        {
                            var single = FindSingleRule(btn);
                            if (single != null)
                            {
                                consumedInGesture.Add(btn);
                                FireRule(single);
                            }
                        }
                        return (IntPtr)1;
                    }
                    else
                    {
                        if (!trackedDown.Contains(btn))
                        {
                            return CallNextHookEx(hookId, nCode, wParam, lParam);
                        }

                        trackedDown.Remove(btn);

                        // Cancel pending long-press if released before threshold
                        if (pendingLongBtn.HasValue && pendingLongBtn.Value == btn)
                        {
                            CancelPendingLongPress();
                        }

                        // If holding a rule, release when ALL buttons in that rule are released
                        if (holdingRule != null && holdingRule.Trigger.Contains(btn))
                        {
                            bool anyStillDown = holdingRule.Trigger.Any(b => trackedDown.Contains(b));
                            if (!anyStillDown)
                            {
                                ReleaseHoldingRule();
                            }
                            if (trackedDown.Count == 0) consumedInGesture.Clear();
                            return (IntPtr)1;
                        }

                        // If not consumed by chord / double-click / long-press
                        if (!consumedInGesture.Contains(btn))
                        {
                            if (FindDoubleRule(btn) != null && trackedDown.Count == 0)
                            {
                                pendingDblBtn = btn;
                                pendingDblTimer.Stop();
                                pendingDblTimer.Start();
                            }
                            else
                            {
                                var single = FindSingleRule(btn);
                                if (single != null)
                                {
                                    FireSingleTapDeferred(single);
                                }
                                else
                                {
                                    MouseBtn replayBtn = btn;
                                    uiSync.Post(_ => ReplayNativeClick(replayBtn), null);
                                }
                            }
                        }

                        if (trackedDown.Count == 0) consumedInGesture.Clear();
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(hookId, nCode, wParam, lParam);
        }

        private static bool TryParseMouseEvent(int msg, uint mouseData, out MouseBtn btn, out bool isDown)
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

        private static void SendKeysDown(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            var inputs = new INPUT[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                ushort vk = keys[i];
                inputs[i].type = INPUT_KEYBOARD;
                inputs[i].U.ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, 0),
                    dwFlags = KeyHelper.IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0,
                    dwExtraInfo = MAGIC_TAG
                };
            }
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void SendKeysUp(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            var inputs = new INPUT[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                ushort vk = keys[keys.Length - 1 - i];
                inputs[i].type = INPUT_KEYBOARD;
                inputs[i].U.ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, 0),
                    dwFlags = KEYEVENTF_KEYUP | (KeyHelper.IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
                    dwExtraInfo = MAGIC_TAG
                };
            }
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        private static void ReplayNativeClick(MouseBtn btn)
        {
            uint downFlag = 0, upFlag = 0, data = 0;
            switch (btn)
            {
                case MouseBtn.Right: downFlag = MOUSEEVENTF_RIGHTDOWN; upFlag = MOUSEEVENTF_RIGHTUP; break;
                case MouseBtn.Middle: downFlag = MOUSEEVENTF_MIDDLEDOWN; upFlag = MOUSEEVENTF_MIDDLEUP; break;
                case MouseBtn.X1: downFlag = MOUSEEVENTF_XDOWN; upFlag = MOUSEEVENTF_XUP; data = XBUTTON1; break;
                case MouseBtn.X2: downFlag = MOUSEEVENTF_XDOWN; upFlag = MOUSEEVENTF_XUP; data = XBUTTON2; break;
                default: return;
            }
            var inputs = new INPUT[2];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].U.mi = new MOUSEINPUT { mouseData = data, dwFlags = downFlag, dwExtraInfo = MAGIC_TAG };
            inputs[1].type = INPUT_MOUSE;
            inputs[1].U.mi = new MOUSEINPUT { mouseData = data, dwFlags = upFlag, dwExtraInfo = MAGIC_TAG };
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        public void Dispose()
        {
            ResetAndRelease();
            pendingDblTimer.Dispose();
            pendingLongTimer.Dispose();
            UninstallHook();
        }
    }
}
