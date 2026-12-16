using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntDisplay
{
    public class CaptureRegionOverlay : Form
    {
        public event Action<Rectangle> CaptureBoundsChanged;

        private const int GripSize = 14;
        private bool _dragging = false;
        private bool _resizing = false;
        private Point _dragStart;
        private Rectangle _startBounds;
        private readonly Label _lblInfo;

        public CaptureRegionOverlay(Rectangle initialBounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = initialBounds;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            DoubleBuffered = true;
            MinimumSize = new Size(120, 120);

            _lblInfo = new Label
            {
                AutoSize = true,
                BackColor = Color.FromArgb(18, 24, 36),
                ForeColor = Color.Cyan,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Location = new Point(6, 6),
                Padding = new Padding(4, 2, 4, 2),
                Text = FormatLabel()
            };
            _lblInfo.MouseDown += (s, e) => BeginMove(e);
            _lblInfo.MouseMove += (s, e) => ContinueDrag(PointToClient(_lblInfo.PointToScreen(e.Location)));
            _lblInfo.MouseUp += (s, e) => EndDrag();
            Controls.Add(_lblInfo);

            MouseDown += (s, e) =>
            {
                if (e.Location.X >= Width - GripSize && e.Location.Y >= Height - GripSize)
                {
                    _resizing = true;
                    _dragStart = Cursor.Position;
                    _startBounds = Bounds;
                }
                else
                {
                    BeginMove(e);
                }
            };
            MouseMove += (s, e) =>
            {
                if (!_dragging && !_resizing)
                {
                    Cursor = (e.X >= Width - GripSize && e.Y >= Height - GripSize)
                        ? Cursors.SizeNWSE
                        : Cursors.SizeAll;
                }
                ContinueDrag(e.Location);
            };
            MouseUp += (s, e) => EndDrag();
        }

        private void BeginMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStart = Cursor.Position;
                _startBounds = Bounds;
            }
        }

        private void ContinueDrag(Point clientPt)
        {
            Point cur = Cursor.Position;
            int dx = cur.X - _dragStart.X;
            int dy = cur.Y - _dragStart.Y;
            if (_dragging)
            {
                Location = new Point(_startBounds.Left + dx, _startBounds.Top + dy);
                NotifyChanged();
            }
            else if (_resizing)
            {
                int w = Math.Max(MinimumSize.Width, _startBounds.Width + dx);
                int h = Math.Max(MinimumSize.Height, _startBounds.Height + dy);
                if ((ModifierKeys & Keys.Shift) == Keys.Shift)
                {
                    int sq = Math.Max(w, h);
                    w = sq; h = sq;
                }
                Size = new Size(w, h);
                NotifyChanged();
            }
        }

        private void EndDrag()
        {
            _dragging = false;
            _resizing = false;
        }

        private void NotifyChanged()
        {
            _lblInfo.Text = FormatLabel();
            if (CaptureBoundsChanged != null)
                CaptureBoundsChanged(CaptureBounds);
        }

        public Rectangle CaptureBounds
        {
            get { return new Rectangle(Left + 4, Top + 4, Math.Max(32, Width - 8), Math.Max(32, Height - 8)); }
        }

        private string FormatLabel()
        {
            Rectangle r = CaptureBounds;
            return string.Format("AIO Capture {0}x{1} (Drag / Shift+Resize)", r.Width, r.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Color.Cyan, 3f))
                e.Graphics.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
            using (var br = new SolidBrush(Color.Cyan))
                e.Graphics.FillRectangle(br, Width - GripSize, Height - GripSize, GripSize, GripSize);
        }
    }
}
