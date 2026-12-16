using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AntDisplay
{
    public enum UiThemeMode
    {
        Violet,
        Indigo,
        Blue,
        Green,
        Yellow,
        Orange,
        Red,
        Pink,
        Colorful
    }

    public static class ThemePalette
    {
        // VIBGYOR + Pink base colors
        public static readonly Color[] Spectrum = new[]
        {
            Color.FromArgb(139, 92, 246),  // Violet
            Color.FromArgb(99, 102, 241),  // Indigo
            Color.FromArgb(59, 130, 246),  // Blue
            Color.FromArgb(16, 185, 129),  // Green
            Color.FromArgb(234, 179, 8),   // Yellow
            Color.FromArgb(249, 115, 22),  // Orange
            Color.FromArgb(239, 68, 68),   // Red
            Color.FromArgb(236, 72, 153)   // Pink
        };

        public static Color GetPrimaryAccent(UiThemeMode mode, double phase01)
        {
            if (mode == UiThemeMode.Colorful)
                return SampleSpectrum(phase01);
            int idx = Math.Max(0, Math.Min(Spectrum.Length - 1, (int)mode));
            return Spectrum[idx];
        }

        public static Color GetSecondaryAccent(UiThemeMode mode, double phase01)
        {
            if (mode == UiThemeMode.Colorful)
                return SampleSpectrum((phase01 + 0.35) % 1.0);
            Color baseCol = GetPrimaryAccent(mode, phase01);
            return Blend(baseCol, Color.White, 0.22);
        }

        public static Color SampleSpectrum(double t)
        {
            t = t - Math.Floor(t);
            double scaled = t * Spectrum.Length;
            int i0 = (int)Math.Floor(scaled) % Spectrum.Length;
            int i1 = (i0 + 1) % Spectrum.Length;
            double frac = scaled - Math.Floor(scaled);
            return Blend(Spectrum[i0], Spectrum[i1], frac);
        }

        public static Color Blend(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color GetReadableForeground(Color bg)
        {
            double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
            return lum > 0.65 ? Color.FromArgb(15, 23, 42) : Color.White;
        }
    }

    public static class RoundedGdi
    {
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        public static GraphicsPath CreatePath(Rectangle bounds, int radius)
        {
            var gp = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }

        public static void ApplyRoundRegion(Control ctrl, int radius)
        {
            if (ctrl == null || ctrl.Width <= 2 || ctrl.Height <= 2) return;
            IntPtr hRgn = CreateRoundRectRgn(0, 0, ctrl.Width + 1, ctrl.Height + 1, radius * 2, radius * 2);
            if (hRgn != IntPtr.Zero)
            {
                var old = ctrl.Region;
                ctrl.Region = Region.FromHrgn(hRgn);
                if (old != null) old.Dispose();
                DeleteObject(hRgn);
            }
        }
    }

    public class RoundedPanel : Panel
    {
        public int CornerRadius = 12;
        public Color BorderColor = Color.FromArgb(59, 130, 246);
        public Color FillColor = Color.FromArgb(26, 36, 54);
        public float BorderWidth = 1.5f;

        public RoundedPanel()
        {
            BackColor = FillColor;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RoundedGdi.ApplyRoundRegion(this, CornerRadius);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rc = new Rectangle(0, 0, Math.Max(4, Width - 1), Math.Max(4, Height - 1));
            using (var gp = RoundedGdi.CreatePath(rc, CornerRadius))
            using (var br = new SolidBrush(FillColor))
            using (var p = new Pen(BorderColor, BorderWidth))
            {
                e.Graphics.FillPath(br, gp);
                e.Graphics.DrawPath(p, gp);
            }
        }
    }

    public class RoundedButton : Button
    {
        public int CornerRadius = 10;
        public Color ThemeBorderColor = Color.FromArgb(90, 140, 220);
        public float BorderWidth = 1.3f;
        public Color? CustomForeColor = null;
        public bool DrawActiveIndicator = false;
        private bool _hover = false;

        public RoundedButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RoundedGdi.ApplyRoundRegion(this, CornerRadius);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = BackColor;
            if (!Enabled) bg = Color.FromArgb(45, 55, 72);
            else if (_hover) bg = ThemePalette.Blend(bg, Color.White, 0.14);

            Color fg = CustomForeColor ?? ThemePalette.GetReadableForeground(bg);
            var rc = new Rectangle(0, 0, Math.Max(4, Width - 1), Math.Max(4, Height - 1));
            using (var gp = RoundedGdi.CreatePath(rc, CornerRadius))
            using (var br = new SolidBrush(bg))
            using (var p = new Pen(ThemeBorderColor, BorderWidth))
            using (var tb = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                e.Graphics.FillPath(br, gp);
                if (DrawActiveIndicator)
                {
                    using (var bar = new SolidBrush(Color.FromArgb(220, ThemeBorderColor)))
                        e.Graphics.FillRectangle(bar, 18, Height - 4, Math.Max(8, Width - 36), 3);
                }
                e.Graphics.DrawPath(p, gp);
                e.Graphics.DrawString(Text, Font, tb, new RectangleF(3, 1, Width - 6, Height - 2), sf);
            }
        }
    }

    public class RoundedComboBox : ComboBox
    {
        public int CornerRadius = 8;
        public Color BorderColor = Color.FromArgb(59, 130, 246);
        private bool _hover = false;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PAINTSTRUCT
        {
            public IntPtr hdc;
            [MarshalAs(UnmanagedType.Bool)] public bool fErase;
            public RECT rcPaint;
            [MarshalAs(UnmanagedType.Bool)] public bool fRestore;
            [MarshalAs(UnmanagedType.Bool)] public bool fIncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] rgbReserved;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

        public RoundedComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Color.FromArgb(15, 23, 42);
            ForeColor = Color.White;
            ItemHeight = 20;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RoundedGdi.ApplyRoundRegion(this, CornerRadius);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = sel ? ThemePalette.Blend(BorderColor, Color.FromArgb(15, 23, 42), 0.55) : Color.FromArgb(15, 23, 42);
            using (var br = new SolidBrush(bg))
                e.Graphics.FillRectangle(br, e.Bounds);

            string text = Items[e.Index].ToString();
            using (var tb = new SolidBrush(Color.White))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            {
                var tr = new RectangleF(e.Bounds.X + 8, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 14), e.Bounds.Height);
                e.Graphics.DrawString(text, Font, tb, tr, sf);
            }
        }

        private void DrawComboFace(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color fill = _hover
                ? ThemePalette.Blend(BorderColor, Color.FromArgb(15, 23, 42), 0.85)
                : Color.FromArgb(15, 23, 42);
            var rc = new Rectangle(0, 0, Math.Max(4, Width - 1), Math.Max(4, Height - 1));
            using (var gp = RoundedGdi.CreatePath(rc, CornerRadius))
            using (var bgBr = new SolidBrush(fill))
            {
                g.FillPath(bgBr, gp);
            }

            int dropW = 24;
            using (var sepPen = new Pen(Color.FromArgb(65, BorderColor), 1f))
                g.DrawLine(sepPen, Width - dropW, 5, Width - dropW, Height - 6);

            string labelText = SelectedItem != null ? SelectedItem.ToString() : Text;
            if (!string.IsNullOrEmpty(labelText))
            {
                using (var tb = new SolidBrush(ForeColor))
                using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                {
                    var tr = new RectangleF(8, 0, Math.Max(8, Width - dropW - 10), Height);
                    g.DrawString(labelText, Font, tb, tr, sf);
                }
            }

            float cx = Width - dropW / 2f;
            float cy = Height / 2f + 1.5f;
            using (var chevPen = new Pen(BorderColor, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(chevPen, new[]
                {
                    new PointF(cx - 4.2f, cy - 3.0f),
                    new PointF(cx, cy + 1.5f),
                    new PointF(cx + 4.2f, cy - 3.0f)
                });
            }

            using (var gp = RoundedGdi.CreatePath(rc, CornerRadius))
            using (var borderPen = new Pen(BorderColor, Focused ? 1.8f : 1.4f))
                g.DrawPath(borderPen, gp);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0014) // WM_ERASEBKGND: suppress native background erase flicker
            {
                m.Result = (IntPtr)1;
                return;
            }
            if ((m.Msg == 0x0317 || m.Msg == 0x0318) && DropDownStyle == ComboBoxStyle.DropDownList && Width > 4 && Height > 4) // WM_PRINT / WM_PRINTCLIENT
            {
                if (m.WParam != IntPtr.Zero)
                {
                    using (var gDest = Graphics.FromHdc(m.WParam))
                    using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            DrawComboFace(g);
                        gDest.DrawImageUnscaled(bmp, 0, 0);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            if (m.Msg == 0x000F && DropDownStyle == ComboBoxStyle.DropDownList && Width > 4 && Height > 4)
            {
                PAINTSTRUCT ps;
                IntPtr hdc = BeginPaint(Handle, out ps);
                try
                {
                    if (hdc != IntPtr.Zero)
                    {
                        using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            using (var g = Graphics.FromImage(bmp))
                                DrawComboFace(g);
                            using (var gDest = Graphics.FromHdc(hdc))
                                gDest.DrawImageUnscaled(bmp, 0, 0);
                        }
                    }
                }
                finally
                {
                    EndPaint(Handle, ref ps);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
    }

    public class RoundedFieldHost : Panel
    {
        public int CornerRadius = 8;
        public Color BorderColor = Color.FromArgb(59, 130, 246);
        public Color FillColor = Color.FromArgb(15, 23, 42);

        public RoundedFieldHost(Control inner, int x, int y, int w, int h, int radius = 8)
        {
            Location = new Point(x, y);
            Size = new Size(w, h);
            CornerRadius = radius;
            BackColor = FillColor;
            Padding = new Padding(7, 4, 7, 4);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);

            inner.BackColor = FillColor;
            inner.ForeColor = Color.White;
            if (inner is TextBox)
            {
                ((TextBox)inner).BorderStyle = BorderStyle.None;
                inner.Dock = DockStyle.Fill;
            }
            else if (inner is NumericUpDown)
            {
                ((NumericUpDown)inner).BorderStyle = BorderStyle.None;
                inner.Dock = DockStyle.Fill;
            }
            Controls.Add(inner);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RoundedGdi.ApplyRoundRegion(this, CornerRadius);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rc = new Rectangle(0, 0, Math.Max(4, Width - 1), Math.Max(4, Height - 1));
            using (var gp = RoundedGdi.CreatePath(rc, CornerRadius))
            using (var br = new SolidBrush(FillColor))
            using (var p = new Pen(BorderColor, 1.4f))
            {
                e.Graphics.FillPath(br, gp);
                e.Graphics.DrawPath(p, gp);
            }
        }
    }
}
