using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace SideButtonsToRCtrl
{
    public enum MouseBtn
    {
        Left = 1,
        Right = 2,
        Middle = 3,
        X1 = 4,       // 后侧键
        X2 = 5,       // 前侧键
        WheelUp = 6,
        WheelDown = 7
    }

    public enum ActionMode
    {
        Hold = 0, // 按住
        Tap = 1   // 点击
    }

    public class MappingRule
    {
        public bool Enabled { get; set; }
        public MouseBtn[] Trigger { get; set; }
        public int ClickCount { get; set; } // 1 = 单按/组合/长按, 2 = 双击
        public int HoldMs { get; set; }     // 0 = 非长按, >=500 = 长按阈值(ms)
        public ushort[] TargetKeys { get; set; }
        public ActionMode Action { get; set; }

        public MappingRule()
        {
            Enabled = true;
            Trigger = new MouseBtn[0];
            ClickCount = 1;
            HoldMs = 0;
            TargetKeys = new ushort[0];
            Action = ActionMode.Hold;
        }

        public bool IsValid
        {
            get { return Trigger != null && Trigger.Length > 0 && TargetKeys != null && TargetKeys.Length > 0; }
        }

        public bool IsActive
        {
            get { return Enabled && IsValid; }
        }

        public bool HasWheel
        {
            get { return Trigger != null && Trigger.Any(b => b == MouseBtn.WheelUp || b == MouseBtn.WheelDown); }
        }

        public bool IsDoubleClick
        {
            get { return Trigger != null && Trigger.Length == 1 && ClickCount == 2 && HoldMs == 0 && !HasWheel; }
        }

        public bool IsLongPress
        {
            get { return Trigger != null && Trigger.Length == 1 && HoldMs > 0 && !HasWheel; }
        }

        public MappingRule Clone()
        {
            return new MappingRule
            {
                Enabled = Enabled,
                Trigger = Trigger != null ? (MouseBtn[])Trigger.Clone() : new MouseBtn[0],
                ClickCount = ClickCount == 2 ? 2 : 1,
                HoldMs = HoldMs > 0 ? HoldMs : 0,
                TargetKeys = TargetKeys != null ? (ushort[])TargetKeys.Clone() : new ushort[0],
                Action = Action
            };
        }
    }

    public class AppConfig
    {
        public const int RuleCount = 5;

        public List<MappingRule> Rules { get; set; }
        public bool ShowOverlay { get; set; }

        public AppConfig()
        {
            ShowOverlay = true;
            Rules = new List<MappingRule>();
            // Default Rule 1: Both side buttons -> Right Ctrl (Hold)
            Rules.Add(new MappingRule
            {
                Enabled = true,
                Trigger = new[] { MouseBtn.X1, MouseBtn.X2 },
                ClickCount = 1,
                HoldMs = 0,
                TargetKeys = new ushort[] { 0xA3 },
                Action = ActionMode.Hold
            });
            while (Rules.Count < RuleCount)
            {
                Rules.Add(new MappingRule { Enabled = true });
            }
        }

        public AppConfig Clone()
        {
            return new AppConfig
            {
                ShowOverlay = ShowOverlay,
                Rules = Rules.Select(r => r.Clone()).ToList()
            };
        }

        public static string ConfigPath
        {
            get
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                return Path.Combine(dir ?? ".", "settings.ini");
            }
        }

        public static AppConfig Load()
        {
            var cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigPath)) return cfg;
                var lines = File.ReadAllLines(ConfigPath, Encoding.UTF8);
                bool hasV2Rules = lines.Any(l => l.Trim().StartsWith("Rule1=", StringComparison.OrdinalIgnoreCase));

                if (!hasV2Rules)
                {
                    foreach (var raw in lines)
                    {
                        var line = raw.Trim();
                        if (line.StartsWith("ShowOverlay=", StringComparison.OrdinalIgnoreCase))
                        {
                            bool so;
                            if (bool.TryParse(line.Substring("ShowOverlay=".Length).Trim(), out so)) cfg.ShowOverlay = so;
                        }
                        else if (line.StartsWith("TargetKeys=", StringComparison.OrdinalIgnoreCase))
                        {
                            var keys = ParseUshorts(line.Substring("TargetKeys=".Length).Trim());
                            if (keys.Length > 0) cfg.Rules[0].TargetKeys = keys;
                        }
                    }
                    return cfg;
                }

                var parsedRules = new MappingRule[RuleCount];
                for (int i = 0; i < RuleCount; i++) parsedRules[i] = new MappingRule { Enabled = true };

                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();

                    if (k.Equals("ShowOverlay", StringComparison.OrdinalIgnoreCase))
                    {
                        bool so;
                        if (bool.TryParse(v, out so)) cfg.ShowOverlay = so;
                    }
                    else if (k.StartsWith("Rule", StringComparison.OrdinalIgnoreCase))
                    {
                        int idx;
                        if (int.TryParse(k.Substring(4), out idx) && idx >= 1 && idx <= RuleCount)
                        {
                            // Format: enabled|X1,X2|163|Hold|clickCount|holdMs
                            var parts = v.Split('|');
                            if (parts.Length >= 4)
                            {
                                var rule = new MappingRule();
                                bool en;
                                rule.Enabled = bool.TryParse(parts[0], out en) ? en : true;
                                rule.Trigger = ParseMouseBtns(parts[1]);
                                rule.TargetKeys = ParseUshorts(parts[2]);
                                ActionMode am;
                                rule.Action = Enum.TryParse(parts[3], true, out am) ? am : ActionMode.Hold;

                                int cc = 1;
                                if (parts.Length >= 5 && int.TryParse(parts[4].Trim(), out cc) && cc == 2 && rule.Trigger.Length == 1)
                                    rule.ClickCount = 2;
                                else
                                    rule.ClickCount = 1;

                                int hm = 0;
                                if (parts.Length >= 6 && int.TryParse(parts[5].Trim(), out hm) && hm >= 300 && rule.Trigger.Length == 1)
                                {
                                    rule.HoldMs = hm;
                                    rule.ClickCount = 1;
                                }

                                parsedRules[idx - 1] = rule;
                            }
                        }
                    }
                }
                cfg.Rules = parsedRules.ToList();
            }
            catch
            {
                // Keep defaults on error
            }
            return cfg;
        }

        public void Save()
        {
            var lines = new List<string>
            {
                "# MouseKeyMapper Settings",
                "ShowOverlay=" + ShowOverlay
            };
            for (int i = 0; i < Rules.Count; i++)
            {
                var r = Rules[i];
                string trig = string.Join(",", (r.Trigger ?? new MouseBtn[0]).Select(b => b.ToString()));
                string keys = string.Join(",", (r.TargetKeys ?? new ushort[0]).Select(k => k.ToString()));
                int cc = r.IsDoubleClick ? 2 : 1;
                int hm = r.IsLongPress ? r.HoldMs : 0;
                lines.Add(string.Format("Rule{0}={1}|{2}|{3}|{4}|{5}|{6}", i + 1, r.Enabled, trig, keys, r.Action, cc, hm));
            }
            File.WriteAllLines(ConfigPath, lines, Encoding.UTF8);
        }

        private static MouseBtn[] ParseMouseBtns(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return new MouseBtn[0];
            var list = new List<MouseBtn>();
            foreach (var part in s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                MouseBtn b;
                if (Enum.TryParse(part.Trim(), true, out b) && !list.Contains(b)) list.Add(b);
            }
            return KeyHelper.NormalizeMouseButtons(list);
        }

        private static ushort[] ParseUshorts(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return new ushort[0];
            return s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => { ushort c; return ushort.TryParse(p.Trim(), out c) ? c : (ushort)0; })
                .Where(c => c != 0)
                .ToArray();
        }
    }

    public static class KeyHelper
    {
        public static MouseBtn[] NormalizeMouseButtons(IEnumerable<MouseBtn> btns)
        {
            var list = btns.Distinct().Take(2).ToList();
            if (list.Count == 2)
            {
                if (list[0] == MouseBtn.Left || list[0] == MouseBtn.WheelUp || list[0] == MouseBtn.WheelDown)
                {
                    var tmp = list[0];
                    list[0] = list[1];
                    list[1] = tmp;
                }
                else if (list.Contains(MouseBtn.X1) && list.Contains(MouseBtn.X2))
                {
                    list[0] = MouseBtn.X1;
                    list[1] = MouseBtn.X2;
                }
            }
            return list.ToArray();
        }

        public static string FormatMouseBtn(MouseBtn b)
        {
            switch (b)
            {
                case MouseBtn.Left: return "左键";
                case MouseBtn.Right: return "右键";
                case MouseBtn.Middle: return "中键";
                case MouseBtn.X1: return "后侧键";
                case MouseBtn.X2: return "前侧键";
                case MouseBtn.WheelUp: return "滚轮上";
                case MouseBtn.WheelDown: return "滚轮下";
                default: return b.ToString();
            }
        }

        public static string FormatSeconds(int ms)
        {
            double sec = ms / 1000.0;
            return sec.ToString("0.#", CultureInfo.InvariantCulture) + "s";
        }

        public static string FormatMouseTrigger(MouseBtn[] btns, int clickCount, int holdMs)
        {
            if (btns == null || btns.Length == 0) return "点击按鼠标录入";
            string baseStr = string.Join(" + ", btns.Select(FormatMouseBtn));
            if (btns.Length == 1 && holdMs > 0)
                return "长按 " + baseStr + " (" + FormatSeconds(holdMs) + ")";
            if (btns.Length == 1 && clickCount == 2)
                return baseStr + " ×2";
            return baseStr;
        }

        public static bool IsModifierVk(ushort vk)
        {
            return vk == 0xA2 || vk == 0xA3 || vk == 0x11 ||
                   vk == 0xA0 || vk == 0xA1 || vk == 0x10 ||
                   vk == 0xA4 || vk == 0xA5 || vk == 0x12 ||
                   vk == 0x5B || vk == 0x5C;
        }

        public static bool IsExtendedKey(ushort vk)
        {
            switch (vk)
            {
                case 0xA3: case 0xA5: case 0x5B: case 0x5C: case 0x5D:
                case 0x21: case 0x22: case 0x23: case 0x24:
                case 0x25: case 0x26: case 0x27: case 0x28:
                case 0x2D: case 0x2E: case 0x6F: case 0x90: case 0x2C:
                    return true;
                default:
                    return false;
            }
        }

        public static string FormatVk(ushort vk)
        {
            switch (vk)
            {
                case 0xA3: return "Right Ctrl";
                case 0xA2: return "Left Ctrl";
                case 0x11: return "Ctrl";
                case 0xA5: return "Right Alt";
                case 0xA4: return "Left Alt";
                case 0x12: return "Alt";
                case 0xA1: return "Right Shift";
                case 0xA0: return "Left Shift";
                case 0x10: return "Shift";
                case 0x5B: return "Left Win";
                case 0x5C: return "Right Win";
                case 0x14: return "CapsLock";
                case 0x20: return "Space";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x1B: return "Esc";
                case 0x08: return "Backspace";
                case 0x2E: return "Delete";
                case 0x25: return "←";
                case 0x26: return "↑";
                case 0x27: return "→";
                case 0x28: return "↓";
                case 0xC0: return "`";
                case 0xBD: return "-";
                case 0xBB: return "=";
                case 0xDB: return "[";
                case 0xDD: return "]";
                case 0xDC: return "\\";
                case 0xBA: return ";";
                case 0xDE: return "'";
                case 0xBC: return ",";
                case 0xBE: return ".";
                case 0xBF: return "/";
                default:
                    if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
                    if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
                    if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
                    return ((Keys)vk).ToString();
            }
        }

        public static string FormatKeys(ushort[] keys)
        {
            if (keys == null || keys.Length == 0) return "点击按键盘录入";
            return string.Join(" + ", keys.Select(FormatVk));
        }
    }
}
