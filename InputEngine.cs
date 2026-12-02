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

        // Max interval between 1st click release and 2nd click press for double-click
        private const int DoubleClickWindowMs = 280;
        // Realistic human key press duration for Tap mode so IMEs (e.g. WeType) reliably catch rapid toggles
        private const int TapHoldDurationMs = 90;
        // Microswitch bounce guard (ms)
        private const int SwitchBounceGuardMs = 25;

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

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const int OBJID_WINDOW = 0;

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private readonly SynchronizationContext uiSync;
        private readonly LowLevelMouseProc hookProc;
        private IntPtr hookId = IntPtr.Zero;
        private readonly WinEventDelegate winEventProc;
        private IntPtr fgEventHook = IntPtr.Zero;
        private IntPtr showEventHook = IntPtr.Zero;
        private int lastPromoteTick = 0;

        private AppConfig config;
        private List<MappingRule> activeRules = new List<MappingRule>();
        private bool enabled = true;
        private bool suspendedForRecording = false;

        // Swallowed physical buttons currently held down
        private readonly HashSet<MouseBtn> trackedDown = new HashSet<MouseBtn>();
        // Last physical DOWN timestamp per button (for microswitch bounce filtering without trapping stale UP)
        private readonly Dictionary<MouseBtn, int> lastDownTick = new Dictionary<MouseBtn, int>();
        // Buttons that already participated in a fired rule during the current gesture
        private readonly HashSet<MouseBtn> consumedInGesture = new HashSet<MouseBtn>();

        // Pending 1st click waiting for possible 2nd click (double-click detection)
        private MouseBtn? pendingDblBtn = null;
        private readonly System.Windows.Forms.Timer pendingDblTimer;

        // Live 25ms tick timer + Stopwatches for accurate long-press & live hold display
        private readonly System.Windows.Forms.Timer liveTickTimer;
        // Zero-gap hook re-promotion timer (keeps our WH_MOUSE_LL ahead of dynamic IME hooks)
        private readonly System.Windows.Forms.Timer promoteHookTimer;
        private int promoteStep = 0;
        private MouseBtn? pendingLongBtn = null;
        private MappingRule pendingLongRule = null;
        private readonly Stopwatch activeWatch = new Stopwatch();

        // Currently held rule (for ActionMode.Hold)
        private MappingRule holdingRule = null;
        private ushort[] heldKeys = null;

        // (stage, keyLabel, elapsedSec, thresholdSec)
        public event Action<OverlayStage, string, double, double> OverlayUpdated;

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
        public bool IsCharging { get { return pendingLongRule != null; } }

        public InputEngine(AppConfig initialConfig, SynchronizationContext sync)
        {
            uiSync = sync;

            pendingDblTimer = new System.Windows.Forms.Timer { Interval = DoubleClickWindowMs };
            pendingDblTimer.Tick += (s, e) => FlushPendingSingleTap();

            liveTickTimer = new System.Windows.Forms.Timer { Interval = 25 };
            liveTickTimer.Tick += OnLiveTick;

            promoteHookTimer = new System.Windows.Forms.Timer { Interval = 150 };
            promoteHookTimer.Tick += OnPromoteHookTick;

            UpdateConfig(initialConfig);
            hookProc = HookCallback;
            winEventProc = OnWinEvent;
            InstallHook();
            InstallWinEventHooks();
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

        private void InstallWinEventHooks()
        {
            try
            {
                if (fgEventHook == IntPtr.Zero)
                    fgEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                if (showEventHook == IntPtr.Zero)
                    showEventHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            }
            catch { }
        }

        private void UninstallWinEventHooks()
        {
            if (fgEventHook != IntPtr.Zero) { UnhookWinEvent(fgEventHook); fgEventHook = IntPtr.Zero; }
            if (showEventHook != IntPtr.Zero) { UnhookWinEvent(showEventHook); showEventHook = IntPtr.Zero; }
        }

        private void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;
            if (!enabled || suspendedForRecording || trackedDown.Count > 0) return;

            int now = Environment.TickCount;
            if (unchecked(now - lastPromoteTick) < 120) return;
            PromoteHookToFront();
        }

        private void PromoteHookToFront()
        {
            if (suspendedForRecording) return;
            lastPromoteTick = Environment.TickCount;
            IntPtr oldHook = hookId;
            try
            {
                using (var curProcess = Process.GetCurrentProcess())
                using (var curModule = curProcess.MainModule)
                {
                    IntPtr newHook = SetWindowsHookEx(WH_MOUSE_LL, hookProc, GetModuleHandle(curModule.ModuleName), 0);
                    if (newHook != IntPtr.Zero)
                    {
                        hookId = newHook;
                        if (oldHook != IntPtr.Zero) UnhookWindowsHookEx(oldHook);
                    }
                }
            }
            catch { }
        }

        private void ScheduleHookPromotion()
        {
            // Re-promote at +50ms, +200ms, +500ms, +1200ms after firing a key
            promoteStep = 0;
            promoteHookTimer.Stop();
            promoteHookTimer.Interval = 50;
            promoteHookTimer.Start();
        }

        private void OnPromoteHookTick(object sender, EventArgs e)
        {
            promoteHookTimer.Stop();
            PromoteHookToFront();
            promoteStep++;
            if (promoteStep == 1)
            {
                promoteHookTimer.Interval = 150; // +200ms total
                promoteHookTimer.Start();
            }
            else if (promoteStep == 2)
            {
                promoteHookTimer.Interval = 300; // +500ms total
                promoteHookTimer.Start();
            }
            else if (promoteStep == 3)
            {
                promoteHookTimer.Interval = 700; // +1200ms total
                promoteHookTimer.Start();
            }
        }

        private void CancelPendingDoubleClick()
        {
            pendingDblTimer.Stop();
            pendingDblBtn = null;
        }

        private void CancelPendingLongPress(bool hideOverlay)
        {
            bool wasCharging = pendingLongRule != null;
            pendingLongBtn = null;
            pendingLongRule = null;
            if (holdingRule == null)
            {
                liveTickTimer.Stop();
                activeWatch.Reset();
            }
            if (wasCharging && hideOverlay && holdingRule == null)
            {
                EmitOverlay(OverlayStage.Hidden, "", 0, 0);
            }
        }

        private void OnLiveTick(object sender, EventArgs e)
        {
            if (!enabled || suspendedForRecording)
            {
                liveTickTimer.Stop();
                return;
            }

            // Case 1: Charging a long-press rule
            if (pendingLongRule != null && pendingLongBtn.HasValue)
            {
                MouseBtn btn = pendingLongBtn.Value;
                MappingRule rule = pendingLongRule;
                if (!trackedDown.Contains(btn) || consumedInGesture.Contains(btn))
                {
                    CancelPendingLongPress(true);
                    return;
                }

                long elapsedMs = activeWatch.ElapsedMilliseconds;
                double elapsedSec = elapsedMs / 1000.0;
                double thresholdSec = rule.HoldMs / 1000.0;
                string label = KeyHelper.FormatKeys(rule.TargetKeys);

                if (elapsedMs >= rule.HoldMs)
                {
                    // Threshold reached! Trigger the long-press rule immediately
                    pendingLongBtn = null;
                    pendingLongRule = null;
                    consumedInGesture.Add(btn);
                    FireRule(rule, elapsedSec);
                }
                else
                {
                    EmitOverlay(OverlayStage.Charging, label, elapsedSec, thresholdSec);
                }
                return;
            }

            // Case 2: Actively holding a mapped key (ActionMode.Hold)
            if (holdingRule != null)
            {
                double elapsedSec = activeWatch.ElapsedMilliseconds / 1000.0;
                string label = KeyHelper.FormatKeys(holdingRule.TargetKeys);
                EmitOverlay(OverlayStage.Holding, label, elapsedSec, 0);
                return;
            }

            liveTickTimer.Stop();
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
                FireTapRule(single, 0.0);
            }
            else
            {
                ReplayNativeClick(btn);
            }
        }

        public void ResetAndRelease()
        {
            CancelPendingDoubleClick();
            CancelPendingLongPress(false);
            bool wasHolding = holdingRule != null;
            if (holdingRule != null && heldKeys != null)
            {
                SendKeysUp(heldKeys);
            }
            holdingRule = null;
            heldKeys = null;
            liveTickTimer.Stop();
            activeWatch.Reset();
            trackedDown.Clear();
            consumedInGesture.Clear();

            if (wasHolding || true)
            {
                EmitOverlay(OverlayStage.Hidden, "", 0, 0);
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

        private void FireRule(MappingRule rule, double initialElapsedSec)
        {
            string label = KeyHelper.FormatKeys(rule.TargetKeys);
            if (rule.Action == ActionMode.Hold && !rule.HasWheel)
            {
                if (holdingRule != null) ReleaseHoldingRule();
                holdingRule = rule;
                heldKeys = (ushort[])rule.TargetKeys.Clone();
                SendKeysDown(heldKeys);

                if (!activeWatch.IsRunning) activeWatch.Restart();
                liveTickTimer.Start();
                EmitOverlay(OverlayStage.Holding, label, activeWatch.ElapsedMilliseconds / 1000.0, 0);
                uiSync.Post(_ => ScheduleHookPromotion(), null);
            }
            else
            {
                liveTickTimer.Stop();
                activeWatch.Reset();
                FireTapRule(rule, initialElapsedSec);
            }
        }

        private void FireTapRule(MappingRule rule, double elapsedSec)
        {
            var copy = (ushort[])rule.TargetKeys.Clone();
            string label = KeyHelper.FormatKeys(copy);
            EmitOverlay(OverlayStage.Triggered, label, elapsedSec, 0);
            SendTapWithDuration(copy, TapHoldDurationMs);
            uiSync.Post(_ => ScheduleHookPromotion(), null);
        }

        private void SendTapWithDuration(ushort[] keys, int durationMs)
        {
            uiSync.Post(_ =>
            {
                SendKeysDown(keys);
                var upTimer = new System.Windows.Forms.Timer { Interval = Math.Max(20, durationMs) };
                upTimer.Tick += (s, e) =>
                {
                    upTimer.Stop();
                    upTimer.Dispose();
                    SendKeysUp(keys);
                };
                upTimer.Start();
            }, null);
        }

        private void ReleaseHoldingRule()
        {
            if (holdingRule != null)
            {
                var keys = heldKeys;
                holdingRule = null;
                heldKeys = null;
                liveTickTimer.Stop();
                activeWatch.Reset();
                if (keys != null) SendKeysUp(keys);
                EmitOverlay(OverlayStage.Hidden, "", 0, 0);
            }
        }

        private void EmitOverlay(OverlayStage stage, string keyLabel, double elapsedSec, double thresholdSec)
        {
            var handler = OverlayUpdated;
            if (handler != null)
            {
                uiSync.Post(_ => handler(stage, keyLabel, elapsedSec, thresholdSec), null);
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
                                CancelPendingLongPress(false);
                                foreach (var b in chordRule.Trigger) if (b != wheelBtn) consumedInGesture.Add(b);
                                FireRule(chordRule, 0.0);
                                return (IntPtr)1;
                            }
                            var singleWheel = FindSingleRule(wheelBtn);
                            if (singleWheel != null)
                            {
                                FireRule(singleWheel, 0.0);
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

                        // Only ignore hardware bounce within 25ms; if older, recover cleanly from any missed UP event
                        int nowTick = Environment.TickCount;
                        int prevTick;
                        if (trackedDown.Contains(btn))
                        {
                            if (lastDownTick.TryGetValue(btn, out prevTick) && unchecked(nowTick - prevTick) < SwitchBounceGuardMs)
                            {
                                return (IntPtr)1;
                            }
                            // Stale DOWN state (previous UP was missed): recover cleanly for this new press
                            if (pendingLongBtn.HasValue && pendingLongBtn.Value == btn) CancelPendingLongPress(false);
                            if (holdingRule != null && holdingRule.Trigger.Contains(btn)) ReleaseHoldingRule();
                            trackedDown.Remove(btn);
                        }
                        lastDownTick[btn] = nowTick;

                        // Fresh press of btn: ensure no stale consumed state lingers
                        consumedInGesture.Remove(btn);
                        trackedDown.Add(btn);

                        // Priority 1: Check 2-button chord match
                        var chord = FindMatchingChord(btn);
                        if (chord != null)
                        {
                            CancelPendingDoubleClick();
                            CancelPendingLongPress(false);
                            foreach (var b in chord.Trigger) consumedInGesture.Add(b);
                            activeWatch.Restart();
                            FireRule(chord, 0.0);
                            return (IntPtr)1;
                        }

                        // Priority 2: Check 2nd click of a double-click rule
                        if (pendingDblBtn.HasValue && pendingDblBtn.Value == btn)
                        {
                            CancelPendingDoubleClick();
                            CancelPendingLongPress(false);
                            var dblRule = FindDoubleRule(btn);
                            if (dblRule != null)
                            {
                                consumedInGesture.Add(btn);
                                activeWatch.Restart();
                                FireRule(dblRule, 0.0);
                                return (IntPtr)1;
                            }
                        }

                        // Priority 3: Start live long-press countdown immediately if this button has a long-press rule
                        var longRule = FindLongPressRule(btn);
                        if (longRule != null)
                        {
                            CancelPendingLongPress(false);
                            pendingLongBtn = btn;
                            pendingLongRule = longRule;
                            activeWatch.Restart();
                            liveTickTimer.Start();
                            EmitOverlay(
                                OverlayStage.Charging,
                                KeyHelper.FormatKeys(longRule.TargetKeys),
                                0.0,
                                longRule.HoldMs / 1000.0
                            );
                            return (IntPtr)1;
                        }

                        // Priority 4: If NOT part of chord, double-click, or long-press, fire 1-button rule immediately
                        if (!IsPartOfAnyChord(btn) && FindDoubleRule(btn) == null)
                        {
                            var single = FindSingleRule(btn);
                            if (single != null)
                            {
                                consumedInGesture.Add(btn);
                                activeWatch.Restart();
                                FireRule(single, 0.0);
                            }
                        }
                        return (IntPtr)1;
                    }
                    else
                    {
                        if (!trackedDown.Contains(btn))
                        {
                            // Orphan UP for a mapped button indicates another hook intercepted its DOWN; self-heal hook order
                            if (ShouldSwallowDown(btn))
                            {
                                uiSync.Post(_ => PromoteHookToFront(), null);
                            }
                            return CallNextHookEx(hookId, nCode, wParam, lParam);
                        }

                        trackedDown.Remove(btn);

                        // Cancel pending long-press if released before threshold
                        if (pendingLongBtn.HasValue && pendingLongBtn.Value == btn)
                        {
                            CancelPendingLongPress(true);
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
                                    FireTapRule(single, 0.0);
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
                    dwExtraInfo = UIntPtr.Zero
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
                    dwExtraInfo = UIntPtr.Zero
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
            UninstallWinEventHooks();
            ResetAndRelease();
            promoteHookTimer.Stop();
            promoteHookTimer.Dispose();
            pendingDblTimer.Dispose();
            liveTickTimer.Dispose();
            UninstallHook();
        }
    }
}
