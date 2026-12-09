using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Binaural spatializer pad: compass-style XY pad feeding
/// BinauralPannerNode. Horizontal = azimuth bearing (centre = front,
/// left-of-centre = source left, right-of-centre = source right,
/// both edges = directly rear). Vertical = elevation (+90 top .. -90
/// bottom). Mouse wheel = distance 0.5–20 m. Right-click resets and
/// disables the panner (neutral monitor).
/// </summary>
public sealed class SpatialPad : Control
{
    /// <summary>(azimuthDeg, elevationDeg, distanceM, engaged)</summary>
    public event Action<float, float, float, bool>? SpatialChanged;

    private bool _dragging;
    private bool _engaged;
    private float _azimuth, _elevation, _distanceM = 1f;

    /// <summary>Optional caption drawn above the pad (e.g. "SRC A").</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "";

    public SpatialPad()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(22, 24, 30);
        Size = new Size(104, 96);
    }

    private Rectangle Inner()
    {
        int m = 10;
        return new Rectangle(m, m, Width - 2 * m, Height - 2 * m);
    }

    // pad X -> azimuth: nx 0..1 maps +180 (rear) .. -180 (rear) through
    // +90 (left) at nx=0.25, 0 (front) at nx=0.5, -90 (right) at nx=0.75
    private static float XToAzimuth(float nx) => 180f - nx * 360f;
    private static float AzimuthToX(float az) => (180f - az) / 360f;
    private static float YToElevation(float ny) => (0.5f - ny) * 180f;
    private static float ElevationToY(float el) => 0.5f - el / 180f;

    private void Emit() => SpatialChanged?.Invoke(_azimuth, _elevation, _distanceM, _engaged);

    private void UpdateFromPoint(Point p)
    {
        var r = Inner();
        float nx = Math.Clamp((p.X - r.Left) / (float)r.Width, 0f, 1f);
        float ny = Math.Clamp((p.Y - r.Top) / (float)r.Height, 0f, 1f);
        _azimuth = Math.Clamp(XToAzimuth(nx), -180f, 180f);
        _elevation = Math.Clamp(YToElevation(ny), -90f, 90f);
        _engaged = true;
        Invalidate();
        Emit();
    }

    public void Reset()
    {
        _azimuth = 0; _elevation = 0; _distanceM = 1f; _engaged = false;
        Invalidate();
        Emit();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromPoint(e.Location); }
        else if (e.Button == MouseButtons.Right) Reset();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) UpdateFromPoint(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        // wheel = distance: up = closer, down = farther
        _distanceM = Math.Clamp(_distanceM * (e.Delta > 0 ? 0.8f : 1.25f), 0.3f, 30f);
        _engaged = true;
        Invalidate();
        Emit();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = Inner();

        using var bg = new SolidBrush(Color.FromArgb(16, 18, 24));
        g.FillRectangle(bg, r);
        using var pen = new Pen(Color.FromArgb(70, 100, 130));
        g.DrawRectangle(pen, r);

        int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;

        // bearing ticks: front at centre, L/R quarters, rear at edges
        using var axis = new Pen(Color.FromArgb(50, 70, 90));
        g.DrawLine(axis, r.Left, cy, r.Right, cy);
        g.DrawLine(axis, cx, r.Top, cx, r.Bottom);
        // quarter ticks
        g.DrawLine(axis, r.Left + r.Width / 4, cy - 4, r.Left + r.Width / 4, cy + 4);
        g.DrawLine(axis, r.Right - r.Width / 4, cy - 4, r.Right - r.Width / 4, cy + 4);

        if (!string.IsNullOrEmpty(Title))
        {
            const TextFormatFlags flags = TextFormatFlags.NoPadding
                | TextFormatFlags.Top | TextFormatFlags.Left;
            using var tf = new Font(Font.FontFamily, 6.5f, FontStyle.Bold);
            var sz = TextRenderer.MeasureText(Title, tf,
                new Size(int.MaxValue, int.MaxValue), flags);
            // bottom of the caption sits 1px above the box's top edge
            int ty = Math.Max(-2, r.Top - sz.Height - 1);
            TextRenderer.DrawText(g, Title, tf, new Point(r.Left, ty),
                Color.FromArgb(150, 170, 200), flags);
        }

        using var f = new Font(Font.FontFamily, 7f);
        // +90 azimuth = source LEFT -> drawn on pad's left quarter
        TextRenderer.DrawText(g, "L", f, new Point(r.Left + r.Width / 4 - 4, cy - 12), Color.Gray);
        TextRenderer.DrawText(g, "R", f, new Point(r.Right - r.Width / 4 - 4, cy - 12), Color.Gray);
        TextRenderer.DrawText(g, "F", f, new Point(cx - 3, r.Top + 2), Color.Gray);
        TextRenderer.DrawText(g, "B", f, new Point(r.Left + 2, r.Top + 2), Color.Gray);
        TextRenderer.DrawText(g, "T", f, new Point(r.Right - 8, r.Top + 2), Color.Gray);
        TextRenderer.DrawText(g, "D", f, new Point(r.Left + 2, r.Bottom - 12), Color.Gray);

        float nx = AzimuthToX(_azimuth);
        float ny = ElevationToY(_elevation);
        int dx = r.Left + (int)(nx * r.Width);
        int dy = r.Top + (int)(ny * r.Height);
        var dotColor = _engaged ? Color.FromArgb(120, 200, 255) : Color.FromArgb(90, 100, 115);
        using var db = new SolidBrush(dotColor);
        g.FillEllipse(db, dx - 6, dy - 6, 12, 12);
        using var dp = new Pen(Color.FromArgb(160, 210, 240), 1.5f);
        g.DrawEllipse(dp, dx - 6, dy - 6, 12, 12);
    }
}
