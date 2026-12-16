using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AntDisplay
{
    public enum DisplayMode
    {
        SystemDashboard,
        ScreenMirrorRegion,
        ScreenMirrorMonitor,
        ScreenMirrorWindow,
        CustomText,
        StaticImage,
        DiagnosticPattern
    }

    public enum MirrorScaleMode
    {
        FitLetterbox,
        FillCrop,
        Stretch
    }

    public enum HudStyle
    {
        CyberSlant,
        QuadGrid,
        DualSplit,
        ClockMinimal,
        ClassicCards
    }

    public enum HudMetric
    {
        CpuLoad,
        CpuTemp,
        CpuClock,
        GpuTemp,
        GpuLoad,
        GpuClock,
        GpuPower,
        GpuVram,
        RamPercent,
        RamGB,
        DiskUsedPercent,
        NetDown,
        NetUp,
        Time,
        DateDay,
        None
    }

    public class RenderConfig
    {
        public DisplayMode Mode = DisplayMode.SystemDashboard;
        public int RotationDegrees = 0; // 0, 90, 180, 270
        public Color AccentColor = Color.FromArgb(0, 212, 255);
        public Color BackgroundColor = Color.FromArgb(12, 16, 24);
        public Color TextColor = Color.White;

        // HUD / Theme Overlay
        public HudStyle DashboardStyle = HudStyle.CyberSlant;
        public string DashboardBgPath = "";
        public bool DashboardUseCosmicFallback = true;
        public int HudOpacityPercent = 78;
        public bool HudTextShadow = true;
        public HudMetric SlotPrimary = HudMetric.GpuTemp;
        public HudMetric Slot1 = HudMetric.CpuTemp;
        public HudMetric Slot2 = HudMetric.CpuLoad;
        public HudMetric Slot3 = HudMetric.GpuLoad;
        public HudMetric Slot4 = HudMetric.DiskUsedPercent;

        // Custom text
        public string CustomMessage = "ADDONCASESCREENS\nACS\n{TIME}\nGPU {GPU_TEMP} | CPU {CPU}";
        public float CustomFontSize = 22f;

        // Screen mirror
        public Rectangle CaptureRegion = new Rectangle(100, 100, 480, 480);
        public int MonitorIndex = 0;
        public IntPtr WindowHandle = IntPtr.Zero;
        public MirrorScaleMode ScaleMode = MirrorScaleMode.FillCrop;
        public bool ShowCursor = true;

        // Image
        public string ImagePath = "";
    }

    public class DisplayRenderer : IDisposable
    {
        private Image _loadedImage;
        private string _loadedImagePath;
        private FrameDimension _gifDim;
        private int _gifFrameCount = 1;
        private int _gifFrameIndex = 0;
        private int[] _gifDelaysMs;
        private DateTime _lastGifStep = DateTime.MinValue;
        private Bitmap _cosmicCache;
        private Color _cosmicCacheAccent;
        private int _diagFrameCounter = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll")]
        private static extern bool DrawIcon(IntPtr hDC, int X, int Y, IntPtr hIcon);

        public Bitmap Render(RenderConfig cfg, TelemetrySnapshot stats, int panelW = WchWinUsbTransport.Width, int panelH = WchWinUsbTransport.Height)
        {
            int w = Math.Max(64, panelW);
            int h = Math.Max(64, panelH);
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(cfg.BackgroundColor);

                switch (cfg.Mode)
                {
                    case DisplayMode.SystemDashboard:
                        DrawDashboard(g, cfg, stats, w, h);
                        break;
                    case DisplayMode.ScreenMirrorRegion:
                        DrawScreenRegion(g, cfg.CaptureRegion, cfg, w, h);
                        break;
                    case DisplayMode.ScreenMirrorMonitor:
                        DrawMonitor(g, cfg, w, h);
                        break;
                    case DisplayMode.ScreenMirrorWindow:
                        DrawWindow(g, cfg, w, h);
                        break;
                    case DisplayMode.CustomText:
                        DrawCustomText(g, cfg, stats, w, h);
                        break;
                    case DisplayMode.StaticImage:
                        DrawImage(g, cfg, w, h);
                        break;
                    case DisplayMode.DiagnosticPattern:
                        DrawDiagnostic(g, w, h);
                        break;
                }
            }

            if (cfg.RotationDegrees == 90) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);
            else if (cfg.RotationDegrees == 180) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
            else if (cfg.RotationDegrees == 270) bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);

            return bmp;
        }

        private void DrawDashboard(Graphics g, RenderConfig cfg, TelemetrySnapshot s, int panelW, int panelH)
        {
            if (!TryDrawImageOrGif(g, cfg.DashboardBgPath, cfg.ScaleMode, panelW, panelH))
            {
                if (cfg.DashboardUseCosmicFallback)
                    DrawCosmicBackdrop(g, cfg.AccentColor, panelW, panelH);
            }

            float scale = Math.Min(panelW / 320f, panelH / 320f);
            float ox = (panelW - 320f * scale) / 2f;
            float oy = (panelH - 320f * scale) / 2f;
            GraphicsState state = g.Save();
            g.TranslateTransform(ox, oy);
            g.ScaleTransform(scale, scale);

            switch (cfg.DashboardStyle)
            {
                case HudStyle.CyberSlant:
                    DrawCyberSlantHud(g, cfg, s);
                    break;
                case HudStyle.QuadGrid:
                    DrawQuadGridHud(g, cfg, s);
                    break;
                case HudStyle.DualSplit:
                    DrawDualSplitHud(g, cfg, s);
                    break;
                case HudStyle.ClockMinimal:
                    DrawClockMinimalHud(g, cfg, s);
                    break;
                default:
                    DrawClassicCardsHud(g, cfg, s);
                    break;
            }
            g.Restore(state);
        }

        private void DrawCosmicBackdrop(Graphics g, Color accent, int w, int h)
        {
            if (_cosmicCache == null || _cosmicCacheAccent != accent || _cosmicCache.Width != w || _cosmicCache.Height != h)
            {
                if (_cosmicCache != null) _cosmicCache.Dispose();
                _cosmicCache = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                _cosmicCacheAccent = accent;
                using (var bg = Graphics.FromImage(_cosmicCache))
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var lg = new LinearGradientBrush(
                        new Point(0, 0), new Point(w, h),
                        Color.FromArgb(14, 24, 48), Color.FromArgb(10, 12, 22)))
                    {
                        bg.FillRectangle(lg, 0, 0, w, h);
                    }
                    using (var gp = new GraphicsPath())
                    {
                        int ew = (int)(w * 0.94);
                        int eh = (int)(h * 0.81);
                        gp.AddEllipse((int)(-w * 0.18), (int)(-h * 0.12), ew, eh);
                        using (var pgb = new PathGradientBrush(gp))
                        {
                            pgb.CenterColor = Color.FromArgb(95, accent.R, accent.G, accent.B);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, accent.R, accent.G, accent.B) };
                            bg.FillEllipse(pgb, (int)(-w * 0.18), (int)(-h * 0.12), ew, eh);
                        }
                    }
                    using (var gp2 = new GraphicsPath())
                    {
                        int ew2 = (int)(w * 0.78);
                        int eh2 = (int)(h * 0.75);
                        gp2.AddEllipse((int)(w * 0.4), (int)(h * 0.34), ew2, eh2);
                        using (var pgb2 = new PathGradientBrush(gp2))
                        {
                            pgb2.CenterColor = Color.FromArgb(75, 168, 85, 247);
                            pgb2.SurroundColors = new[] { Color.FromArgb(0, 168, 85, 247) };
                            bg.FillEllipse(pgb2, (int)(w * 0.4), (int)(h * 0.34), ew2, eh2);
                        }
                    }
                    var rng = new Random(2842);
                    for (int i = 0; i < 48; i++)
                    {
                        int sx = rng.Next(4, Math.Max(8, w - 4));
                        int sy = rng.Next(4, Math.Max(8, h - 4));
                        int a = rng.Next(40, 170);
                        int sz = rng.Next(1, 3);
                        using (var br = new SolidBrush(Color.FromArgb(a, 255, 255, 255)))
                            bg.FillEllipse(br, sx, sy, sz, sz);
                    }
                }
            }
            g.DrawImageUnscaled(_cosmicCache, 0, 0);
        }

        private static void FormatMetric(HudMetric m, TelemetrySnapshot s, out string label, out string value, out double ratio)
        {
            label = "";
            value = "";
            ratio = 0;
            switch (m)
            {
                case HudMetric.CpuLoad:
                    label = "CPU";
                    value = string.Format("{0:0}%", Math.Round(s.CpuLoadPercent));
                    ratio = s.CpuLoadPercent / 100.0;
                    break;
                case HudMetric.CpuTemp:
                    if (s.CpuTempC.HasValue)
                    {
                        label = "CPU TEMP";
                        value = string.Format("{0:0}°", Math.Round(s.CpuTempC.Value));
                        ratio = s.CpuTempC.Value / 100.0;
                    }
                    else
                    {
                        label = "CPU CLK";
                        value = string.Format("{0:0.0}G", s.CpuClockMHz / 1000.0);
                        ratio = Math.Min(1.0, s.CpuClockMHz / 5500.0);
                    }
                    break;
                case HudMetric.CpuClock:
                    label = "CPU CLK";
                    value = string.Format("{0:0.0}G", s.CpuClockMHz / 1000.0);
                    ratio = Math.Min(1.0, s.CpuClockMHz / 5500.0);
                    break;
                case HudMetric.GpuTemp:
                    label = "GPU";
                    value = s.GpuTempC.HasValue ? string.Format("{0:0}°", Math.Round(s.GpuTempC.Value)) : "--°";
                    ratio = s.GpuTempC.HasValue ? s.GpuTempC.Value / 100.0 : 0;
                    break;
                case HudMetric.GpuLoad:
                    label = "GPU";
                    value = string.Format("{0:0}%", Math.Round(s.GpuLoadPercent));
                    ratio = s.GpuLoadPercent / 100.0;
                    break;
                case HudMetric.GpuClock:
                    label = "GPU CLK";
                    value = string.Format("{0:0}M", s.GpuClockMHz);
                    ratio = Math.Min(1.0, s.GpuClockMHz / 3000.0);
                    break;
                case HudMetric.GpuPower:
                    label = "GPU PWR";
                    value = string.Format("{0:0}W", s.GpuPowerW);
                    ratio = Math.Min(1.0, s.GpuPowerW / 300.0);
                    break;
                case HudMetric.GpuVram:
                    label = "VRAM";
                    value = string.Format("{0:0.0}G", s.GpuVramUsedGB);
                    ratio = s.GpuVramTotalGB > 0 ? s.GpuVramUsedGB / s.GpuVramTotalGB : 0;
                    break;
                case HudMetric.RamPercent:
                    label = "RAM";
                    value = string.Format("{0:0}%", Math.Round(s.RamLoadPercent));
                    ratio = s.RamLoadPercent / 100.0;
                    break;
                case HudMetric.RamGB:
                    label = "MEMORY";
                    value = string.Format("{0:0.0}G", s.RamUsedGB);
                    ratio = s.RamLoadPercent / 100.0;
                    break;
                case HudMetric.DiskUsedPercent:
                    label = "DISK";
                    value = string.Format("{0:0}%", Math.Round(s.DiskUsedPercent));
                    ratio = s.DiskUsedPercent / 100.0;
                    break;
                case HudMetric.NetDown:
                    label = "NET DN";
                    value = FormatSpeed(s.NetDownKBps);
                    ratio = Math.Min(1.0, s.NetDownKBps / 10240.0);
                    break;
                case HudMetric.NetUp:
                    label = "NET UP";
                    value = FormatSpeed(s.NetUpKBps);
                    ratio = Math.Min(1.0, s.NetUpKBps / 5120.0);
                    break;
                case HudMetric.Time:
                    label = "TIME";
                    value = s.Now.ToString("HH:mm");
                    ratio = s.Now.Second / 60.0;
                    break;
                case HudMetric.DateDay:
                    label = s.Now.ToString("ddd").ToUpperInvariant();
                    value = s.Now.ToString("MM.dd");
                    ratio = 1.0;
                    break;
                case HudMetric.None:
                default:
                    break;
            }
            ratio = Math.Max(0, Math.Min(1.0, ratio));
        }

        private static void DrawTextWithShadow(Graphics g, string text, Font font, Brush brush, RectangleF rect, StringFormat sf, bool shadow)
        {
            if (shadow)
            {
                using (var sb = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
                {
                    var r2 = new RectangleF(rect.X + 1.5f, rect.Y + 1.5f, rect.Width, rect.Height);
                    g.DrawString(text, font, sb, r2, sf);
                }
            }
            g.DrawString(text, font, brush, rect, sf);
        }

        private static void DrawTextWithShadow(Graphics g, string text, Font font, Brush brush, float x, float y, bool shadow)
        {
            if (shadow)
            {
                using (var sb = new SolidBrush(Color.FromArgb(190, 0, 0, 0)))
                    g.DrawString(text, font, sb, x + 1.5f, y + 1.5f);
            }
            g.DrawString(text, font, brush, x, y);
        }

        private static int HudAlpha(RenderConfig cfg, int maxAlpha = 235)
        {
            int pct = Math.Max(0, Math.Min(100, cfg.HudOpacityPercent));
            return (pct * maxAlpha) / 100;
        }

        private void DrawCyberSlantHud(Graphics g, RenderConfig cfg, TelemetrySnapshot s)
        {
            int plateAlpha = HudAlpha(cfg, 232);
            int ringBgAlpha = Math.Max(40, HudAlpha(cfg, 240));
            bool sh = cfg.HudTextShadow || plateAlpha < 120;

            using (var bPlate = new SolidBrush(Color.FromArgb(plateAlpha, 8, 10, 14)))
            using (var bPlateLight = new SolidBrush(Color.FromArgb(Math.Min(255, plateAlpha), 16, 20, 28)))
            using (var bText = new SolidBrush(cfg.TextColor))
            using (var bMuted = new SolidBrush(Color.FromArgb(220, 210, 222, 238)))
            using (var bAccent = new SolidBrush(cfg.AccentColor))
            using (var pDivider = new Pen(cfg.AccentColor, 2.5f))
            using (var fClock = new Font("Segoe UI", 33f, FontStyle.Bold))
            using (var fGaugeVal = new Font("Segoe UI", 19f, FontStyle.Bold))
            using (var fGaugeLbl = new Font("Segoe UI", 8.5f, FontStyle.Bold))
            using (var fSlotVal = new Font("Segoe UI", 22f, FontStyle.Bold))
            using (var fRowVal = new Font("Segoe UI", 20f, FontStyle.Bold))
            using (var fRowLbl = new Font("Segoe UI", 14f, FontStyle.Bold))
            using (var fTiny = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            {
                // Top-right slanted clock banner
                PointF[] clockPoly = {
                    new PointF(76, 82), new PointF(286, 82),
                    new PointF(302, 148), new PointF(76, 148)
                };
                if (plateAlpha > 0) g.FillPolygon(bPlate, clockPoly);

                // Lower-left slanted block (Slot 1)
                PointF[] leftPoly = {
                    new PointF(28, 126), new PointF(68, 126),
                    new PointF(146, 260), new PointF(28, 260)
                };
                if (plateAlpha > 0) g.FillPolygon(bPlateLight, leftPoly);

                // Middle-right strip (Slot 2)
                PointF[] midRightPoly = {
                    new PointF(84, 151), new PointF(294, 151),
                    new PointF(294, 198), new PointF(110, 198)
                };
                if (plateAlpha > 0) g.FillPolygon(bPlate, midRightPoly);

                // Bottom-right strip (Slot 3)
                PointF[] botRightPoly = {
                    new PointF(114, 202), new PointF(304, 202),
                    new PointF(304, 260), new PointF(148, 260)
                };
                if (plateAlpha > 0) g.FillPolygon(bPlate, botRightPoly);

                // Subtle separator lines
                if (plateAlpha > 20)
                {
                    using (var pSub = new Pen(Color.FromArgb(Math.Min(180, plateAlpha), 140, 160, 185), 1f))
                    {
                        g.DrawLine(pSub, 90, 149, 294, 149);
                        g.DrawLine(pSub, 114, 200, 300, 200);
                    }
                }

                // Glowing diagonal cyan slash
                g.DrawLine(pDivider, 68, 126, 146, 260);

                // Time display
                DrawTextWithShadow(g, s.Now.ToString("HH:mm"), fClock, bText, new RectangleF(102, 84, 192, 62), sfCenter, sh);

                // Top-left Circular Gauge (SlotPrimary)
                string pLbl, pVal; double pRat;
                FormatMetric(cfg.SlotPrimary, s, out pLbl, out pVal, out pRat);
                int gx = 16, gy = 48, gsz = 82;
                using (var bRing = new SolidBrush(Color.FromArgb(ringBgAlpha, 8, 10, 14)))
                    g.FillEllipse(bRing, gx, gy, gsz, gsz);
                using (var pRingBg = new Pen(Color.FromArgb(90, 255, 255, 255), 6f))
                    g.DrawEllipse(pRingBg, gx + 6, gy + 6, gsz - 12, gsz - 12);
                float sweep = (float)(Math.Max(0.05, pRat) * 260.0);
                using (var pArc = new Pen(cfg.AccentColor, 6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pArc, gx + 6, gy + 6, gsz - 12, gsz - 12, 140f, sweep);
                DrawTextWithShadow(g, pVal, fGaugeVal, bText, new RectangleF(gx + 6, gy + 16, gsz - 12, 34), sfCenter, sh);
                DrawTextWithShadow(g, pLbl, fGaugeLbl, bMuted, new RectangleF(gx + 6, gy + 50, gsz - 12, 18), sfCenter, sh);

                // Lower-left metric (Slot 1)
                string s1Lbl, s1Val; double s1Rat;
                FormatMetric(cfg.Slot1, s, out s1Lbl, out s1Val, out s1Rat);
                if (cfg.Slot1 != HudMetric.None)
                {
                    DrawTextWithShadow(g, s1Lbl.Replace(" ", "\n"), fTiny, bMuted, 35, 142, sh);
                    using (var pBar = new Pen(cfg.TextColor, 3f))
                        g.DrawLine(pBar, 38, 194, 72, 194);
                    if (s1Val.Length >= 4)
                    {
                        using (var fFit = new Font("Segoe UI", 18.5f, FontStyle.Bold))
                            DrawTextWithShadow(g, s1Val, fFit, bText, 32, 210, sh);
                    }
                    else
                    {
                        DrawTextWithShadow(g, s1Val, fSlotVal, bText, 34, 208, sh);
                    }
                }

                // Middle-right row (Slot 2)
                string s2Lbl, s2Val; double s2Rat;
                FormatMetric(cfg.Slot2, s, out s2Lbl, out s2Val, out s2Rat);
                if (cfg.Slot2 != HudMetric.None)
                {
                    DrawTextWithShadow(g, s2Lbl, fRowLbl, bMuted, 128, 163, sh);
                    DrawTextWithShadow(g, s2Val, fRowVal, bText, new RectangleF(195, 155, 92, 40), sfRight, sh);
                }

                // Bottom-right row (Slot 3) + yellow/accent bar at bottom edge
                string s3Lbl, s3Val; double s3Rat;
                FormatMetric(cfg.Slot3, s, out s3Lbl, out s3Val, out s3Rat);
                if (cfg.Slot3 != HudMetric.None)
                {
                    DrawTextWithShadow(g, s3Lbl, fRowLbl, bMuted, 152, 214, sh);
                    DrawTextWithShadow(g, s3Val, fRowVal, bText, new RectangleF(208, 206, 90, 42), sfRight, sh);
                    Color barCol = Color.FromArgb(245, 185, 66);
                    DrawProgressBar(g, 148, 256, 156, 4, Math.Max(0.15, s3Rat), barCol);
                }
            }
        }

        private void DrawQuadGridHud(Graphics g, RenderConfig cfg, TelemetrySnapshot s)
        {
            int plateAlpha = HudAlpha(cfg, 165);
            bool sh = cfg.HudTextShadow || plateAlpha < 120;
            if (plateAlpha > 0)
            {
                using (var bDim = new SolidBrush(Color.FromArgb(plateAlpha, 6, 10, 18)))
                    g.FillRectangle(bDim, 0, 0, 320, 320);
            }

            using (var pGrid = new Pen(Color.FromArgb(190, 235, 245, 255), 2f))
            {
                g.DrawLine(pGrid, 160, 22, 160, 298);
                g.DrawLine(pGrid, 22, 160, 298, 160);
            }

            HudMetric[] slots = { cfg.Slot1, cfg.Slot2, cfg.Slot3, cfg.Slot4 };
            RectangleF[] boxes = {
                new RectangleF(14, 24, 142, 132),
                new RectangleF(164, 24, 142, 132),
                new RectangleF(14, 166, 142, 132),
                new RectangleF(164, 166, 142, 132)
            };

            using (var fLbl = new Font("Segoe UI", 11.5f, FontStyle.Bold))
            using (var fVal = new Font("Segoe UI", 27f, FontStyle.Bold))
            using (var bTxt = new SolidBrush(cfg.TextColor))
            using (var bMut = new SolidBrush(Color.FromArgb(225, 210, 225, 240)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                for (int i = 0; i < 4; i++)
                {
                    if (slots[i] == HudMetric.None) continue;
                    string lbl, val; double rat;
                    FormatMetric(slots[i], s, out lbl, out val, out rat);
                    var r = boxes[i];
                    DrawTextWithShadow(g, lbl, fLbl, bMut, new RectangleF(r.X, r.Y + 18, r.Width, 26), sf, sh);
                    DrawTextWithShadow(g, val, fVal, bTxt, new RectangleF(r.X, r.Y + 46, r.Width, 62), sf, sh);
                }
            }
        }

        private void DrawDualSplitHud(Graphics g, RenderConfig cfg, TelemetrySnapshot s)
        {
            int plateAlpha = HudAlpha(cfg, 185);
            bool sh = cfg.HudTextShadow || plateAlpha < 120;
            if (plateAlpha > 0)
            {
                using (var bDim = new SolidBrush(Color.FromArgb(plateAlpha, 6, 10, 18)))
                    g.FillRectangle(bDim, 14, 18, 292, 284);
            }

            using (var pDiv = new Pen(cfg.AccentColor, 2f))
                g.DrawLine(pDiv, 160, 28, 160, 240);

            string lLbl, lVal; double lRat;
            string rLbl, rVal; double rRat;
            string s1Lbl, s1Val; double s1Rat;
            string bLbl, bVal; double bRat;
            FormatMetric(cfg.Slot2, s, out lLbl, out lVal, out lRat);
            FormatMetric(cfg.Slot3, s, out rLbl, out rVal, out rRat);
            FormatMetric(cfg.Slot1, s, out s1Lbl, out s1Val, out s1Rat);
            FormatMetric(cfg.Slot4, s, out bLbl, out bVal, out bRat);

            using (var fTag = new Font("Segoe UI", 11f, FontStyle.Bold))
            using (var fBig = new Font("Segoe UI", 28f, FontStyle.Bold))
            using (var fSub = new Font("Segoe UI", 10.5f, FontStyle.Bold))
            using (var bTxt = new SolidBrush(cfg.TextColor))
            using (var bAcc = new SolidBrush(cfg.AccentColor))
            using (var bMut = new SolidBrush(Color.FromArgb(220, 200, 215, 235)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                // Left column
                DrawTextWithShadow(g, "[ " + lLbl + " ]", fTag, bAcc, new RectangleF(16, 32, 140, 26), sf, sh);
                DrawTextWithShadow(g, lVal, fBig, bTxt, new RectangleF(16, 68, 140, 56), sf, sh);
                DrawProgressBar(g, 28, 134, 116, 7, lRat, cfg.AccentColor);
                DrawTextWithShadow(g, string.Format("{0:0}M", s.CpuClockMHz), fSub, bTxt, new RectangleF(16, 198, 140, 26), sf, sh);

                // Right column
                DrawTextWithShadow(g, "[ " + rLbl + " ]", fTag, bAcc, new RectangleF(164, 32, 140, 26), sf, sh);
                DrawTextWithShadow(g, rVal, fBig, bTxt, new RectangleF(164, 68, 140, 56), sf, sh);
                DrawProgressBar(g, 176, 134, 116, 7, rRat, cfg.AccentColor);
                string gSub = s.GpuTempC.HasValue ? string.Format("{0:0}°C | {1:0}M", s.GpuTempC.Value, s.GpuClockMHz) : string.Format("{0:0}M", s.GpuClockMHz);
                DrawTextWithShadow(g, gSub, fSub, bTxt, new RectangleF(164, 198, 140, 26), sf, sh);

                if (cfg.Slot1 != HudMetric.None)
                    DrawTextWithShadow(g, s1Lbl + " " + s1Val, fSub, bMut, new RectangleF(16, 158, 140, 26), sf, sh);

                // Bottom pill
                if (cfg.Slot4 != HudMetric.None)
                {
                    using (var bPill = new SolidBrush(Color.FromArgb(Math.Max(50, plateAlpha), 8, 14, 24)))
                    using (var pPill = new Pen(cfg.AccentColor, 1.5f))
                    {
                        DrawRoundedCard(g, bPill, pPill, 62, 250, 196, 38, 14);
                    }
                    DrawTextWithShadow(g, bLbl + "  •  " + bVal, fTag, bTxt, new RectangleF(62, 250, 196, 38), sf, sh);
                }
            }
        }

        private void DrawClockMinimalHud(Graphics g, RenderConfig cfg, TelemetrySnapshot s)
        {
            int plateAlpha = HudAlpha(cfg, 165);
            bool sh = cfg.HudTextShadow || plateAlpha < 120;
            if (plateAlpha > 0)
            {
                using (var bCard = new SolidBrush(Color.FromArgb(plateAlpha, 6, 10, 18)))
                using (var pCard = new Pen(Color.FromArgb(Math.Min(160, plateAlpha), cfg.AccentColor), 1.5f))
                    DrawRoundedCard(g, bCard, pCard, 18, 28, 284, 264, 16);
            }

            string pLbl, pVal; double pRat;
            string s1Lbl, s1Val; double s1Rat;
            string s4Lbl, s4Val; double s4Rat;
            FormatMetric(cfg.SlotPrimary, s, out pLbl, out pVal, out pRat);
            FormatMetric(cfg.Slot1, s, out s1Lbl, out s1Val, out s1Rat);
            FormatMetric(cfg.Slot4, s, out s4Lbl, out s4Val, out s4Rat);

            using (var fDate = new Font("Segoe UI", 13f, FontStyle.Bold))
            using (var fClock = new Font("Segoe UI", 48f, FontStyle.Bold))
            using (var fStat = new Font("Segoe UI", 15f, FontStyle.Bold))
            using (var bTxt = new SolidBrush(cfg.TextColor))
            using (var bAcc = new SolidBrush(cfg.AccentColor))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                string header = s.Now.ToString("ddd  —  MM.dd");
                DrawTextWithShadow(g, header, fDate, bAcc, new RectangleF(24, 46, 272, 30), sf, sh);
                DrawTextWithShadow(g, s.Now.ToString("HH:mm"), fClock, bTxt, new RectangleF(20, 84, 280, 96), sf, sh);
                DrawProgressBar(g, 48, 192, 224, 6, pRat, cfg.AccentColor);

                string line1 = (cfg.Slot1 != HudMetric.None) ? (s1Lbl + "  " + s1Val) : (pLbl + "  " + pVal);
                string line2 = (cfg.Slot4 != HudMetric.None) ? (s4Lbl + "  " + s4Val) : "";
                DrawTextWithShadow(g, line1, fStat, bTxt, new RectangleF(24, 212, 272, 30), sf, sh);
                if (!string.IsNullOrEmpty(line2))
                    DrawTextWithShadow(g, line2, fStat, bAcc, new RectangleF(24, 244, 272, 30), sf, sh);
            }
        }

        private void DrawClassicCardsHud(Graphics g, RenderConfig cfg, TelemetrySnapshot s)
        {
            int cardAlpha = HudAlpha(cfg, 240);
            if (string.IsNullOrEmpty(cfg.DashboardBgPath) && !cfg.DashboardUseCosmicFallback)
                cardAlpha = 255;
            bool sh = cfg.HudTextShadow || cardAlpha < 130;

            Color cardBg = Color.FromArgb(cardAlpha, 18, 24, 38);
            Color borderCol = Color.FromArgb(Math.Min(255, Math.Max(45, cardAlpha)), 42, 54, 78);
            Color muted = Color.FromArgb(220, 165, 180, 200);

            using (var fTitle = new Font("Segoe UI", 10f, FontStyle.Bold))
            using (var fClock = new Font("Segoe UI", 15f, FontStyle.Bold))
            using (var fBig = new Font("Segoe UI", 22f, FontStyle.Bold))
            using (var fMed = new Font("Segoe UI", 11f, FontStyle.Bold))
            using (var fSmall = new Font("Segoe UI", 8.5f, FontStyle.Regular))
            using (var bAccent = new SolidBrush(cfg.AccentColor))
            using (var bWhite = new SolidBrush(cfg.TextColor))
            using (var bMuted = new SolidBrush(muted))
            using (var bCard = new SolidBrush(cardBg))
            using (var pBorder = new Pen(borderCol, 1f))
            {
                DrawTextWithShadow(g, s.Now.ToString("HH:mm:ss"), fClock, bWhite, 12, 8, sh);
                string dateStr = s.Now.ToString("ddd, dd MMM").ToUpperInvariant();
                SizeF ds = g.MeasureString(dateStr, fSmall);
                DrawTextWithShadow(g, dateStr, fSmall, bAccent, 308 - ds.Width, 14, sh);
                using (var pLine = new Pen(Color.FromArgb(90, cfg.AccentColor), 1f))
                    g.DrawLine(pLine, 12, 38, 308, 38);

                if (cardAlpha > 0) DrawRoundedCard(g, bCard, pBorder, 10, 46, 300, 88, 10);
                DrawTextWithShadow(g, "CPU", fTitle, bAccent, 20, 53, sh);
                DrawTextWithShadow(g, s.CpuName, fSmall, bMuted, 60, 55, sh);
                DrawTextWithShadow(g, string.Format("{0:0}%", s.CpuLoadPercent), fBig, bWhite, 18, 74, sh);

                string cpuRight = s.CpuTempC.HasValue
                    ? string.Format("{0:0.0} °C  |  {1:0.00} GHz", s.CpuTempC.Value, s.CpuClockMHz / 1000.0)
                    : string.Format("{0:0.00} GHz", s.CpuClockMHz / 1000.0);
                SizeF crSz = g.MeasureString(cpuRight, fMed);
                DrawTextWithShadow(g, cpuRight, fMed, bWhite, 300 - crSz.Width, 83, sh);
                DrawProgressBar(g, 20, 117, 280, 7, s.CpuLoadPercent / 100.0, cfg.AccentColor);

                if (cardAlpha > 0) DrawRoundedCard(g, bCard, pBorder, 10, 142, 300, 88, 10);
                Color gpuColor = Color.FromArgb(118, 185, 0);
                if (s.GpuTempC.HasValue && s.GpuTempC.Value >= 80) gpuColor = Color.FromArgb(255, 85, 85);
                else if (s.GpuTempC.HasValue && s.GpuTempC.Value >= 68) gpuColor = Color.FromArgb(255, 180, 50);

                using (var bGpu = new SolidBrush(gpuColor))
                    DrawTextWithShadow(g, "GPU", fTitle, bGpu, 20, 149, sh);
                DrawTextWithShadow(g, s.GpuName, fSmall, bMuted, 60, 151, sh);

                string gpuBig = s.GpuTempC.HasValue ? string.Format("{0:0}°C", s.GpuTempC.Value) : string.Format("{0:0}%", s.GpuLoadPercent);
                DrawTextWithShadow(g, gpuBig, fBig, bWhite, 18, 170, sh);

                string gpuRight = string.Format("{0:0}%  |  {1:0.0}/{2:0} GB  |  {3:0}W",
                    s.GpuLoadPercent, s.GpuVramUsedGB, s.GpuVramTotalGB, s.GpuPowerW);
                SizeF grSz = g.MeasureString(gpuRight, fSmall);
                DrawTextWithShadow(g, gpuRight, fSmall, bWhite, 300 - grSz.Width, 181, sh);
                DrawProgressBar(g, 20, 213, 280, 7, s.GpuLoadPercent / 100.0, gpuColor);

                if (cardAlpha > 0) DrawRoundedCard(g, bCard, pBorder, 10, 238, 145, 72, 10);
                DrawTextWithShadow(g, "MEMORY", fTitle, bAccent, 18, 245, sh);
                DrawTextWithShadow(g, string.Format("{0:0.0} / {1:0} GB", s.RamUsedGB, s.RamTotalGB), fMed, bWhite, 18, 266, sh);
                DrawProgressBar(g, 18, 293, 127, 6, s.RamLoadPercent / 100.0, Color.FromArgb(168, 85, 247));

                if (cardAlpha > 0) DrawRoundedCard(g, bCard, pBorder, 165, 238, 145, 72, 10);
                DrawTextWithShadow(g, "NETWORK", fTitle, bAccent, 173, 245, sh);
                DrawTextWithShadow(g, "DN " + FormatSpeed(s.NetDownKBps), fSmall, bWhite, 173, 267, sh);
                DrawTextWithShadow(g, "UP " + FormatSpeed(s.NetUpKBps), fSmall, bMuted, 173, 286, sh);
            }
        }

        private static string FormatSpeed(double kbps)
        {
            if (kbps >= 1024.0) return string.Format("{0:0.0} MB/s", kbps / 1024.0);
            return string.Format("{0:0} KB/s", kbps);
        }

        private static void DrawRoundedCard(Graphics g, Brush fill, Pen border, int x, int y, int w, int h, int r)
        {
            using (var path = new GraphicsPath())
            {
                int d = r * 2;
                path.AddArc(x, y, d, d, 180, 90);
                path.AddArc(x + w - d, y, d, d, 270, 90);
                path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                path.AddArc(x, y + h - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
        }

        private static void DrawProgressBar(Graphics g, int x, int y, int w, int h, double ratio, Color fillCol)
        {
            ratio = Math.Max(0, Math.Min(1, ratio));
            using (var bg = new SolidBrush(Color.FromArgb(38, 48, 68)))
                g.FillRectangle(bg, x, y, w, h);
            int fw = (int)Math.Round(w * ratio);
            if (fw > 0)
            {
                using (var fg = new SolidBrush(fillCol))
                    g.FillRectangle(fg, x, y, fw, h);
            }
        }

        private void DrawScreenRegion(Graphics g, Rectangle region, RenderConfig cfg, int panelW, int panelH)
        {
            if (region.Width <= 0 || region.Height <= 0) return;
            try
            {
                using (var cap = new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb))
                {
                    using (var cg = Graphics.FromImage(cap))
                    {
                        cg.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size, CopyPixelOperation.SourceCopy);
                        if (cfg.ShowCursor)
                            DrawCursorOnGraphics(cg, region.Left, region.Top);
                    }
                    DrawScaledImage(g, cap, cfg.ScaleMode, panelW, panelH);
                }
            }
            catch (Exception ex)
            {
                using (var f = new Font("Segoe UI", 11f, FontStyle.Bold))
                using (var b = new SolidBrush(Color.Orange))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("Screen capture paused:\n" + ex.Message, f, b, new RectangleF(10, 10, Math.Max(40, panelW - 20), Math.Max(40, panelH - 20)), sf);
            }
        }

        private void DrawMonitor(Graphics g, RenderConfig cfg, int panelW, int panelH)
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length == 0) return;
            int idx = Math.Max(0, Math.Min(screens.Length - 1, cfg.MonitorIndex));
            DrawScreenRegion(g, screens[idx].Bounds, cfg, panelW, panelH);
        }

        private void DrawWindow(Graphics g, RenderConfig cfg, int panelW, int panelH)
        {
            if (cfg.WindowHandle == IntPtr.Zero || !IsWindow(cfg.WindowHandle))
            {
                using (var f = new Font("Segoe UI", 13f, FontStyle.Bold))
                using (var b = new SolidBrush(Color.Orange))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.DrawString("Selected window closed.\nPick another window.", f, b, new RectangleF(10, 10, panelW - 20, panelH - 20), sf);
                }
                return;
            }
            RECT rc;
            if (!GetWindowRect(cfg.WindowHandle, out rc)) return;
            int w = rc.Right - rc.Left;
            int h = rc.Bottom - rc.Top;
            if (w <= 0 || h <= 0) return;

            using (var cap = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var cg = Graphics.FromImage(cap))
                {
                    IntPtr hdc = cg.GetHdc();
                    bool ok = PrintWindow(cfg.WindowHandle, hdc, 2); // PW_RENDERFULLCONTENT
                    cg.ReleaseHdc(hdc);
                    if (!ok)
                    {
                        cg.CopyFromScreen(rc.Left, rc.Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                    }
                }
                DrawScaledImage(g, cap, cfg.ScaleMode, panelW, panelH);
            }
        }

        private static void DrawCursorOnGraphics(Graphics g, int originX, int originY)
        {
            try
            {
                var ci = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
                if (GetCursorInfo(ref ci) && ci.flags == 1 && ci.hCursor != IntPtr.Zero)
                {
                    IntPtr hdc = g.GetHdc();
                    DrawIcon(hdc, ci.ptScreenPos.X - originX, ci.ptScreenPos.Y - originY, ci.hCursor);
                    g.ReleaseHdc(hdc);
                }
            }
            catch { }
        }

        private static void DrawScaledImage(Graphics g, Image img, MirrorScaleMode scaleMode, int dstW, int dstH)
        {
            using (var ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                if (scaleMode == MirrorScaleMode.Stretch)
                {
                    g.DrawImage(img, new Rectangle(0, 0, dstW, dstH), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
                    return;
                }

                double rw = (double)dstW / img.Width;
                double rh = (double)dstH / img.Height;
                double scale = (scaleMode == MirrorScaleMode.FitLetterbox) ? Math.Min(rw, rh) : Math.Max(rw, rh);
                int w = (int)Math.Ceiling(img.Width * scale);
                int h = (int)Math.Ceiling(img.Height * scale);
                int x = (dstW - w) / 2;
                int y = (dstH - h) / 2;
                g.DrawImage(img, new Rectangle(x, y, w, h), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
            }
        }

        private void DrawCustomText(Graphics g, RenderConfig cfg, TelemetrySnapshot s, int panelW, int panelH)
        {
            string msg = cfg.CustomMessage ?? "";
            msg = msg.Replace("{TIME}", s.Now.ToString("HH:mm:ss"))
                     .Replace("{DATE}", s.Now.ToString("yyyy-MM-dd"))
                     .Replace("{CPU}", string.Format("{0:0}%", s.CpuLoadPercent))
                     .Replace("{CPU_TEMP}", s.CpuTempC.HasValue ? string.Format("{0:0}°C", s.CpuTempC.Value) : "N/A")
                     .Replace("{GPU_TEMP}", s.GpuTempC.HasValue ? string.Format("{0:0}°C", s.GpuTempC.Value) : "N/A")
                     .Replace("{GPU_LOAD}", string.Format("{0:0}%", s.GpuLoadPercent))
                     .Replace("{RAM}", string.Format("{0:0.0}/{1:0}GB", s.RamUsedGB, s.RamTotalGB));

            float scale = Math.Min(panelW, panelH) / 320f;
            using (var f = new Font("Segoe UI", Math.Max(8f, cfg.CustomFontSize * scale), FontStyle.Bold))
            using (var b = new SolidBrush(cfg.TextColor))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(msg, f, b, new RectangleF(10, 10, Math.Max(40, panelW - 20), Math.Max(40, panelH - 20)), sf);
            }
        }

        private bool TryDrawImageOrGif(Graphics g, string path, MirrorScaleMode scaleMode, int panelW, int panelH)
        {
            if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                return false;

            try
            {
                if (_loadedImage == null || _loadedImagePath != path)
                {
                    if (_loadedImage != null) { _loadedImage.Dispose(); _loadedImage = null; }
                    _loadedImage = Image.FromFile(path);
                    _loadedImagePath = path;
                    _gifFrameCount = 1;
                    _gifFrameIndex = 0;
                    _gifDelaysMs = null;
                    _lastGifStep = DateTime.UtcNow;
                    try
                    {
                        _gifDim = new FrameDimension(_loadedImage.FrameDimensionsList[0]);
                        _gifFrameCount = Math.Max(1, _loadedImage.GetFrameCount(_gifDim));
                        if (_gifFrameCount > 1)
                        {
                            var prop = _loadedImage.GetPropertyItem(0x5100);
                            if (prop != null && prop.Value != null && prop.Value.Length >= _gifFrameCount * 4)
                            {
                                _gifDelaysMs = new int[_gifFrameCount];
                                for (int i = 0; i < _gifFrameCount; i++)
                                {
                                    int ms = BitConverter.ToInt32(prop.Value, i * 4) * 10;
                                    _gifDelaysMs[i] = Math.Max(30, ms <= 0 ? 60 : ms);
                                }
                            }
                        }
                    }
                    catch { }
                }

                if (_gifFrameCount > 1)
                {
                    int delay = (_gifDelaysMs != null && _gifFrameIndex < _gifDelaysMs.Length) ? _gifDelaysMs[_gifFrameIndex] : 60;
                    if ((DateTime.UtcNow - _lastGifStep).TotalMilliseconds >= delay)
                    {
                        _gifFrameIndex = (_gifFrameIndex + 1) % _gifFrameCount;
                        _loadedImage.SelectActiveFrame(_gifDim, _gifFrameIndex);
                        _lastGifStep = DateTime.UtcNow;
                    }
                }

                DrawScaledImage(g, _loadedImage, scaleMode, panelW, panelH);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void DrawImage(Graphics g, RenderConfig cfg, int panelW, int panelH)
        {
            if (!TryDrawImageOrGif(g, cfg.ImagePath, cfg.ScaleMode, panelW, panelH))
            {
                using (var f = new Font("Segoe UI", 13f, FontStyle.Bold))
                using (var b = new SolidBrush(Color.Gray))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("No image selected", f, b, new RectangleF(0, 0, panelW, panelH), sf);
            }
        }

        private void DrawDiagnostic(Graphics g, int panelW, int panelH)
        {
            _diagFrameCounter++;
            Color[] bars = { Color.White, Color.Yellow, Color.Cyan, Color.Lime, Color.Magenta, Color.Red, Color.Blue, Color.Black };
            float bw = panelW / (float)bars.Length;
            int barH = Math.Max(16, (int)(panelH * 0.14));
            for (int i = 0; i < bars.Length; i++)
            {
                using (var br = new SolidBrush(bars[i]))
                    g.FillRectangle(br, i * bw, 0, bw + 1, barH);
            }

            using (var pRed = new Pen(Color.Red, 3f))
                g.DrawRectangle(pRed, 1, 1, panelW - 3, panelH - 3);
            using (var pLime = new Pen(Color.Lime, 4f))
            {
                int arm = Math.Max(14, Math.Min(panelW, panelH) / 10);
                g.DrawLine(pLime, 6, barH + 3, 6 + arm, barH + 3); g.DrawLine(pLime, 6, barH + 3, 6, barH + 3 + arm);
                g.DrawLine(pLime, panelW - 7, barH + 3, panelW - 7 - arm, barH + 3); g.DrawLine(pLime, panelW - 7, barH + 3, panelW - 7, barH + 3 + arm);
                g.DrawLine(pLime, 6, panelH - 7, 6 + arm, panelH - 7); g.DrawLine(pLime, 6, panelH - 7, 6, panelH - 7 - arm);
                g.DrawLine(pLime, panelW - 7, panelH - 7, panelW - 7 - arm, panelH - 7); g.DrawLine(pLime, panelW - 7, panelH - 7, panelW - 7, panelH - 7 - arm);
            }
            using (var pGrid = new Pen(Color.FromArgb(60, 255, 255, 255), 1f))
            {
                int step = Math.Max(32, Math.Min(panelW, panelH) / 8);
                for (int x = step; x < panelW; x += step) g.DrawLine(pGrid, x, barH, x, panelH - 1);
                for (int y = step; y < panelH; y += step) g.DrawLine(pGrid, 0, y, panelW - 1, y);
            }

            float sc = Math.Min(panelW, panelH) / 320f;
            using (var fBig = new Font("Segoe UI", Math.Max(10f, 19f * sc), FontStyle.Bold))
            using (var fSmall = new Font("Segoe UI", Math.Max(8f, 11f * sc), FontStyle.Bold))
            using (var bW = new SolidBrush(Color.White))
            using (var bY = new SolidBrush(Color.Yellow))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center })
            {
                g.DrawString("TOP", fSmall, bY, new RectangleF(0, barH + 4, panelW, 24), sf);
                g.DrawString(string.Format("{0} x {1} SYNC", panelW, panelH), fBig, bW, new RectangleF(0, panelH * 0.40f, panelW, 42 * sc), sf);
                g.DrawString("FRAME #" + _diagFrameCounter, fBig, bY, new RectangleF(0, panelH * 0.56f, panelW, 42 * sc), sf);
                g.DrawString("BOTTOM", fSmall, bY, new RectangleF(0, panelH - 26 * sc, panelW, 24), sf);
                g.DrawString("L", fSmall, bY, 8, panelH * 0.48f);
                g.DrawString("R", fSmall, bY, panelW - 22 * sc, panelH * 0.48f);
            }
        }

        public void Dispose()
        {
            if (_loadedImage != null) { _loadedImage.Dispose(); _loadedImage = null; }
            if (_cosmicCache != null) { _cosmicCache.Dispose(); _cosmicCache = null; }
        }
    }
}
