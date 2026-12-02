using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SideButtonsToRCtrl
{
    public class OverlayForm : Form
    {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SW_HIDE = 0;

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private string displayText = "语音输入中 · Right Ctrl";

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Opacity = 0.92;
            Size = new Size(250, 42);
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
            int y = area.Bottom - Height - 28;
            Location = new Point(x, y);
        }

        public void ShowStatus(string text)
        {
            displayText = text;
            using (var g = CreateGraphics())
            using (var font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            {
                var sz = g.MeasureString(displayText, font);
                int w = Math.Max(180, (int)Math.Ceiling(sz.Width) + 52);
                Size = new Size(w, 40);
            }
            PositionWindow();
            Invalidate();
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
        }

        public void HideStatus()
        {
            if (IsHandleCreated)
            {
                ShowWindow(Handle, SW_HIDE);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var rect = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var path = CreateRoundedRect(rect, rect.Height / 2))
            using (var bgBrush = new SolidBrush(Color.FromArgb(32, 34, 38)))
            using (var borderPen = new Pen(Color.FromArgb(231, 76, 60), 1.8f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Glowing red dot
            using (var dotBrush = new SolidBrush(Color.FromArgb(235, 77, 75)))
            {
                g.FillEllipse(dotBrush, 16, (Height - 12) / 2, 12, 12);
            }

            using (var font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            {
                var sf = new StringFormat { LineAlignment = StringAlignment.Center };
                g.DrawString(displayText, font, textBrush, new RectangleF(36, 0, Width - 44, Height), sf);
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
