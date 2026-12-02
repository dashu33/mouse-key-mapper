using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SideButtonsToRCtrl
{
    public enum OverlayStage
    {
        Hidden = 0,
        Charging = 1,
        Holding = 2,
        Triggered = 3
    }

    public class OverlayForm : Form
    {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_HIDE = 0;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private OverlayStage stage = OverlayStage.Hidden;
        private string displayText = "";
        private string lastSizedKey = "";
        private double progress = 0.0;
        private bool isShown = false;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Opacity = 0.94;
            Size = new Size(300, 44);
            PositionWindow();
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
                return cp;
            }
        }

        private void PositionWindow()
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            int x = area.Left + (area.Width - Width) / 2;
            // Raised by 1.5x overlay height to stay clear of WeChat Input Method floating bar
            int bottomMargin = 28 + (int)Math.Round(Height * 1.5);
            int y = area.Bottom - Height - bottomMargin;
            Location = new Point(x, y);
        }

        public void UpdateOverlay(OverlayStage newStage, string keyLabel, double elapsedSec, double thresholdSec)
        {
            if (newStage == OverlayStage.Hidden)
            {
                HideStatus();
                return;
            }

            stage = newStage;
            string elapsedStr = elapsedSec.ToString("0.0", CultureInfo.InvariantCulture) + "s";

            if (newStage == OverlayStage.Charging)
            {
                double remain = Math.Max(0.0, thresholdSec - elapsedSec);
                string remainStr = remain.ToString("0.0", CultureInfo.InvariantCulture) + "s";
                displayText = "再按 " + remainStr + " → 按下 " + keyLabel;
                progress = thresholdSec > 0 ? Math.Min(1.0, Math.Max(0.0, elapsedSec / thresholdSec)) : 0.0;
            }
            else if (newStage == OverlayStage.Holding)
            {
                displayText = "已按住 " + elapsedStr + " · 正在按下 " + keyLabel;
                progress = 1.0;
            }
            else // Triggered
            {
                displayText = "已按下 " + keyLabel;
                progress = 1.0;
            }

            // Only recalculate width when keyLabel changes (prevents flicker during 25ms ticks)
            if (lastSizedKey != keyLabel)
            {
                lastSizedKey = keyLabel;
                string sample = "已按住 99.9s · 正在按下 " + keyLabel;
                using (var g = CreateGraphics())
                using (var font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
                {
                    var sz = g.MeasureString(sample, font);
                    int w = Math.Max(230, (int)Math.Ceiling(sz.Width) + 52);
                    Size = new Size(w, 46);
                }
                PositionWindow();
            }

            if (!isShown)
            {
                PositionWindow();
                ShowWindow(Handle, SW_SHOWNOACTIVATE);
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                isShown = true;
            }
            Invalidate();
        }

        public void HideStatus()
        {
            stage = OverlayStage.Hidden;
            if (isShown && IsHandleCreated)
            {
                ShowWindow(Handle, SW_HIDE);
            }
            isShown = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (stage == OverlayStage.Hidden) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color accent;
            if (stage == OverlayStage.Charging)
                accent = Color.FromArgb(52, 152, 219);   // Blue while charging timer
            else if (stage == OverlayStage.Holding)
                accent = Color.FromArgb(231, 76, 60);    // Red while actively holding key
            else
                accent = Color.FromArgb(46, 204, 113);   // Green when triggered

            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var path = CreateRoundedRect(rect, 18))
            using (var bgBrush = new SolidBrush(Color.FromArgb(30, 33, 38)))
            using (var borderPen = new Pen(accent, 1.8f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Status dot
            using (var dotBrush = new SolidBrush(accent))
            {
                g.FillEllipse(dotBrush, 16, 13, 12, 12);
            }

            // Main text
            using (var font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center };
                g.DrawString(displayText, font, textBrush, new RectangleF(35, 3, Width - 45, 31), sf);
            }

            // Bottom progress track & fill
            int barX = 18;
            int barY = Height - 8;
            int barW = Width - 36;
            int barH = 3;
            using (var trackBrush = new SolidBrush(Color.FromArgb(60, 66, 76)))
            {
                g.FillRectangle(trackBrush, barX, barY, barW, barH);
            }
            int fillW = (int)Math.Round(barW * progress);
            if (fillW > 0)
            {
                using (var fillBrush = new SolidBrush(accent))
                {
                    g.FillRectangle(fillBrush, barX, barY, fillW, barH);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
