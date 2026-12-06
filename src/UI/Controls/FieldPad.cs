using System;
using System.Drawing;
using System.Windows.Forms;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Binaural/spatializer XY pad: horizontal = stereo balance (L↔R),
/// vertical = stereo width (mono↔wide). Emits Balance (-1..1) and
/// Width (0..2) whenever the dot moves; centre = neutral.
/// </summary>
public sealed class FieldPad : Control
{
    public event Action<float, float>? FieldChanged;   // (balance, width)
    public event Action? FieldReset;

    private bool _dragging;
    private float _balance, _width = 1f;

    public float Balance => _balance;
    public float FieldWidth => _width;

    public FieldPad()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(22, 24, 30);
        Size = new Size(96, 96);
    }

    private Rectangle Inner()
    {
        int m = 10;
        return new Rectangle(m, m, Width - 2 * m, Height - 2 * m);
    }

    private void UpdateFromPoint(Point p)
    {
        var r = Inner();
        float nx = Math.Clamp((p.X - r.Left) / (float)r.Width, 0f, 1f);
        float ny = Math.Clamp((p.Y - r.Top) / (float)r.Height, 0f, 1f);
        _balance = (nx - 0.5f) * 2f;
        _width = Math.Clamp(1f + (0.5f - ny) * 2f, 0f, 2f);
        Invalidate();
        FieldChanged?.Invoke(_balance, _width);
    }

    public void Reset()
    {
        _balance = 0; _width = 1f;
        Invalidate();
        FieldChanged?.Invoke(0, 1);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { _dragging = true; UpdateFromPoint(e.Location); }
        else if (e.Button == MouseButtons.Right) { Reset(); FieldReset?.Invoke(); }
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

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = Inner();

        using var bg = new SolidBrush(Color.FromArgb(16, 18, 24));
        g.FillRectangle(bg, r);
        using var pen = new Pen(Color.FromArgb(70, 100, 130));
        g.DrawRectangle(pen, r);

        // crosshair at centre
        int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
        using var axis = new Pen(Color.FromArgb(50, 70, 90));
        g.DrawLine(axis, r.Left, cy, r.Right, cy);
        g.DrawLine(axis, cx, r.Top, cx, r.Bottom);

        // corner labels
        using var f = new Font(Font.FontFamily, 7f);
        TextRenderer.DrawText(g, "L", f, new Point(r.Left + 2, r.Top + 2), Color.Gray);
        TextRenderer.DrawText(g, "R", f, new Point(r.Right - 12, r.Top + 2), Color.Gray);
        TextRenderer.DrawText(g, "W", f, new Point(r.Left + 2, r.Bottom - 14), Color.Gray);
        TextRenderer.DrawText(g, "M", f, new Point(r.Right - 12, r.Bottom - 14), Color.Gray);

        // dot
        float nx = 0.5f + _balance / 2f;
        float ny = 0.5f + (1f - _width) / 2f;
        int dx = r.Left + (int)(nx * r.Width);
        int dy = r.Top + (int)(ny * r.Height);
        using var db = new SolidBrush(Color.FromArgb(255, 190, 80));
        g.FillEllipse(db, dx - 6, dy - 6, 12, 12);
        using var dp = new Pen(Color.FromArgb(255, 220, 140), 1.5f);
        g.DrawEllipse(dp, dx - 6, dy - 6, 12, 12);
    }
}
