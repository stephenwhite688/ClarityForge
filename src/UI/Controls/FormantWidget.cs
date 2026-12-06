using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ClarityForge.UI.Audio;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Vowel-space (F1/F2) plotter: classic vowel quadrilateral with reference
/// vowel positions, a fading trail of recent formant estimates around the
/// playhead, and a bright marker for the current frame. Display-grade —
/// helps argue "ah" vs "oh" objectively instead of by ear.
/// </summary>
public sealed class FormantWidget : Control
{
    private List<FormantPoint> _track = new();
    private double _playhead = -1;

    // plot ranges: F1 200–1000 Hz (inverted: open vowels low), F2 500–3500 Hz
    private const float F1Min = 200, F1Max = 1000;
    private const float F2Min = 500, F2Max = 3500;

    private static readonly (string V, float F1, float F2)[] Vowels =
    {
        ("/i/", 270, 2290), ("/ɪ/", 390, 1990), ("/eɪ/", 530, 1840),
        ("/ɛ/", 610, 1900), ("/æ/", 660, 1720), ("/ɑ/", 730, 1090),
        ("/ɔ/", 570, 840), ("/oʊ/", 450, 880), ("/ʊ/", 440, 1020),
        ("/u/", 300, 870), ("/ʌ/", 640, 1190), ("/ə/", 500, 1500),
    };

    public FormantWidget()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(18, 19, 24);
        ForeColor = Color.Gainsboro;
    }

    public void SetTrack(List<FormantPoint> track)
    {
        _track = track;
        Invalidate();
    }

    public void SetPlayhead(double sec)
    {
        if (Math.Abs(sec - _playhead) < 0.005) return;
        _playhead = sec;
        Invalidate();
    }

    private PointF ToPlot(float f1, float f2, Rectangle r)
    {
        // F1: bottom = high F1 (open); F2: right = low F2 (back vowels right)
        float x = r.Right - 8 - (f2 - F2Min) / (F2Max - F2Min) * (r.Width - 16);
        float y = r.Bottom - 8 - (f1 - F1Min) / (F1Max - F1Min) * (r.Height - 16);
        return new PointF(x, y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var r = new Rectangle(8, 8, Width - 16, Height - 34);
        if (r.Width < 40 || r.Height < 40) return;

        // quadrilateral border
        using var gridPen = new Pen(Color.FromArgb(60, 90, 110));
        g.DrawRectangle(gridPen, r);

        // F1 / F2 gridlines + labels
        using var tickFont = new Font(Font.FontFamily, 7f);
        for (float f = 400; f <= 900; f += 200)
        {
            var p1 = ToPlot(f, F2Min, r); var p2 = ToPlot(f, F2Max, r);
            g.DrawLine(gridPen, p1, p2);
            TextRenderer.DrawText(g, $"F1 {f:F0}", tickFont,
                new Point(2, (int)p1.Y - 7), Color.Gray);
        }
        for (float f = 1000; f <= 3000; f += 500)
        {
            var p1 = ToPlot(F1Min, f, r); var p2 = ToPlot(F1Max, f, r);
            g.DrawLine(gridPen, p1, p2);
            TextRenderer.DrawText(g, $"F2 {f:F0}", tickFont,
                new Point((int)p1.X - 14, r.Bottom + 2), Color.Gray);
        }
        TextRenderer.DrawText(g, "F1→", tickFont, new Point(2, 2), Color.Gray);
        TextRenderer.DrawText(g, "←F2", tickFont,
            new Point(r.Right - 26, r.Bottom + 2), Color.Gray);

        // reference vowels
        using var vFont = new Font(Font.FontFamily, 7f, FontStyle.Italic);
        foreach (var (v, vf1, vf2) in Vowels)
        {
            var p = ToPlot(vf1, vf2, r);
            using var vp = new Pen(Color.FromArgb(70, 120, 160));
            g.DrawEllipse(vp, p.X - 3, p.Y - 3, 6, 6);
            TextRenderer.DrawText(g, v, vFont,
                new Point((int)p.X + 5, (int)p.Y - 7), Color.FromArgb(120, 140, 160));
        }

        if (_track.Count == 0)
        {
            TextRenderer.DrawText(g, "No voiced frames yet — analyse runs on exhibit load",
                Font, r, Color.Gray,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // trail: points within ±2.5 s of playhead, fading with distance
        const double trailSec = 2.5;
        var near = _track.Where(p => Math.Abs(p.Time - _playhead) <= trailSec)
            .OrderBy(p => p.Time).ToList();
        FormantPoint? cur = null;
        double bestDt = double.MaxValue;
        foreach (var p in near)
        {
            double dt = Math.Abs(p.Time - _playhead);
            if (dt < bestDt) { bestDt = dt; cur = p; }
            float age = (float)Math.Clamp(1.0 - dt / trailSec, 0, 1);
            var pt = ToPlot(p.F1, p.F2, r);
            int alpha = (int)(40 + 180 * age * p.Strength);
            using var bp = new SolidBrush(Color.FromArgb(alpha, 90, 200, 255));
            g.FillEllipse(bp, pt.X - 2.5f, pt.Y - 2.5f, 5, 5);
        }

        // current point: bright marker + readout
        if (cur is { } c && bestDt < 0.25)
        {
            var pt = ToPlot(c.F1, c.F2, r);
            using var cp = new Pen(Color.FromArgb(255, 220, 90), 2f);
            g.DrawEllipse(cp, pt.X - 6, pt.Y - 6, 12, 12);
            using var cb = new SolidBrush(Color.FromArgb(255, 220, 90));
            g.FillEllipse(cb, pt.X - 2.5f, pt.Y - 2.5f, 5, 5);
            string txt = $"F1 {c.F1:F0} Hz   F2 {c.F2:F0} Hz   str {c.Strength:F2}";
            TextRenderer.DrawText(g, txt, Font,
                new Point(10, Height - 26), Color.FromArgb(255, 220, 90));
        }
        else
        {
            TextRenderer.DrawText(g, "playhead outside voiced region",
                Font, new Point(10, Height - 26), Color.Gray);
        }
    }
}
