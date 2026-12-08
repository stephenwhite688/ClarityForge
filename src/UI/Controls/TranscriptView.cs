using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ClarityForge.Processing;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Interactive transcript view: speaker-attributed, word-timestamped.
/// Click a word to seek the playhead; double-click to drop a canvas
/// marker at that word's start time.
/// </summary>
public sealed class TranscriptView : Control
{
    public event Action<double>? SeekRequested;
    public event Action<double, string>? MarkerRequested;

    private sealed class Span
    {
        public required string Text;
        public double StartSec = -1;   // -1 = non-interactive (labels)
        public bool IsWord;
        public Rectangle Rect;         // content coords (y includes scroll)
        public Color Color;
    }

    private sealed class Line
    {
        public readonly List<Span> Spans = new();
        public int Y;
    }

    private static readonly Color[] SpeakerPalette =
    {
        Color.FromArgb(120, 200, 255), Color.FromArgb(255, 170, 90),
        Color.FromArgb(140, 230, 140), Color.FromArgb(255, 130, 170),
        Color.FromArgb(220, 200, 110), Color.FromArgb(190, 150, 255),
    };

    private readonly List<Line> _lines = new();
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Right };
    private int _contentHeight;
    private Span? _hover;
    private bool _hasData;

    public TranscriptView()
    {
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(24, 25, 30);
        ForeColor = Color.Gainsboro;
        Font = new Font("Consolas", 9.5f);
        _scroll.Scroll += (_, _) => Invalidate();
        Controls.Add(_scroll);
    }

    /// <summary>Loads attributed segments + word timings and relayouts.</summary>
    public void SetData(IReadOnlyList<SpeakerAttribution.AttributedSegment> segments,
        IReadOnlyList<TranscriptWord> words)
    {
        _lines.Clear();
        _contentHeight = 0;
        _hasData = segments.Count > 0;
        var speakerColors = new Dictionary<string, Color>();
        var speakerIdx = 0;

        // assign each word to the segment containing its midpoint
        var segWords = new List<List<TranscriptWord>>(segments.Count);
        for (int i = 0; i < segments.Count; i++) segWords.Add(new List<TranscriptWord>());
        foreach (var w in words)
        {
            double mid = (w.StartSec + w.EndSec) / 2;
            int best = -1;
            for (int i = 0; i < segments.Count; i++)
                if (mid >= segments[i].Segment.StartSec && mid <= segments[i].Segment.EndSec)
                { best = i; break; }
            if (best < 0)
                for (int i = 0; i < segments.Count; i++)
                    if (Math.Abs(mid - (segments[i].Segment.StartSec +
                        segments[i].Segment.EndSec) / 2) < 2.0) { best = i; break; }
            if (best >= 0) segWords[best].Add(w);
        }

        var measure = CreateGraphics();
        try
        {
            foreach (var (attr, i) in segments.Select((a, i) => (a, i)))
            {
                var seg = attr.Segment;
                var line = NewLine();
                if (attr.Speaker is { } spk)
                {
                    if (!speakerColors.TryGetValue(spk, out var c))
                        speakerColors[spk] = c = SpeakerPalette[speakerIdx++ % SpeakerPalette.Length];
                    line.Spans.Add(new Span
                    {
                        Text = $"[{spk}] ", Color = c,
                    });
                }
                line.Spans.Add(new Span
                {
                    Text = $"{seg.StartSec / 60:F0}:{seg.StartSec % 60:00.0}  ",
                    Color = Color.FromArgb(110, 115, 125),
                });
                foreach (var w in segWords[i])
                    line.Spans.Add(new Span
                    {
                        Text = w.Text + " ", IsWord = true,
                        StartSec = w.StartSec, Color = ForeColor,
                    });
                WrapLine(line, measure);
            }
        }
        finally { measure.Dispose(); }

        _scroll.Maximum = Math.Max(0, _contentHeight - ClientSize.Height + _scroll.Height);
        _scroll.Value = Math.Min(_scroll.Value, _scroll.Maximum);
        Invalidate();
    }

    private Line NewLine() => new();

    /// <summary>Greedy word-wrap: splits a logical line into visual lines
    /// when it exceeds the control width.</summary>
    private void WrapLine(Line logical, Graphics g)
    {
        var font = Font;
        var maxW = Math.Max(50, ClientSize.Width - _scroll.Width - 12);
        var cur = new Line();
        float x = 4;
        int yBase = _contentHeight;
        foreach (var span in logical.Spans)
        {
            var size = g.MeasureString(span.Text, font);
            if (x > 4 && x + size.Width > maxW)
            {
                FinishLine(cur, yBase); yBase += LineH();
                cur = new Line(); x = 4;
            }
            span.Rect = new Rectangle((int)x, yBase, (int)Math.Ceiling(size.Width), LineH());
            cur.Spans.Add(span);
            x += size.Width;
        }
        if (cur.Spans.Count > 0) FinishLine(cur, yBase);
        _contentHeight = yBase + LineH();
        // remove the logical line placeholder approach — logical lines were
        // never added; only wrapped lines are in _lines.
    }

    private int LineH() => Font.Height + 6;

    private void FinishLine(Line line, int y)
    {
        line.Y = y;
        _lines.Add(line);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _scroll.LargeChange = Math.Max(1, ClientSize.Height / Math.Max(1, LineH()));
        RewrapAll();
    }

    private void RewrapAll()
    {
        // Collect all spans in order, re-wrap into fresh lines.
        var all = _lines.SelectMany(l => l.Spans).ToList();
        _lines.Clear();
        _contentHeight = 0;
        using var g = CreateGraphics();
        var maxW = Math.Max(50, ClientSize.Width - _scroll.Width - 12);
        var cur = new Line();
        float x = 4;
        int y = 0;
        foreach (var span in all)
        {
            var size = g.MeasureString(span.Text, Font);
            if (x > 4 && x + size.Width > maxW)
            {
                cur.Y = y; _lines.Add(cur);
                y += LineH(); cur = new Line(); x = 4;
            }
            span.Rect = new Rectangle((int)x, y, (int)Math.Ceiling(size.Width), LineH());
            cur.Spans.Add(span);
            x += size.Width;
        }
        if (cur.Spans.Count > 0) { cur.Y = y; _lines.Add(cur); }
        _contentHeight = y + LineH();
        _scroll.Maximum = Math.Max(0, _contentHeight - ClientSize.Height + _scroll.Height);
        Invalidate();
    }

    private Span? HitTest(Point pt)
    {
        var p = new Point(pt.X, pt.Y + _scroll.Value);
        foreach (var line in _lines)
        {
            if (p.Y < line.Y || p.Y >= line.Y + LineH()) continue;
            foreach (var s in line.Spans)
                if (s.IsWord && s.Rect.Contains(p)) return s;
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (!ReferenceEquals(hit, _hover))
        {
            _hover = hit;
            Cursor = hit is not null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var hit = HitTest(e.Location);
        if (hit is not null) SeekRequested?.Invoke(hit.StartSec);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var hit = HitTest(e.Location);
        if (hit is not null) MarkerRequested?.Invoke(hit.StartSec, hit.Text.Trim());
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int delta = e.Delta > 0 ? -3 * LineH() : 3 * LineH();
        _scroll.Value = Math.Clamp(_scroll.Value + delta, 0, _scroll.Maximum);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.FillRectangle(new SolidBrush(BackColor), ClientRectangle);
        int viewTop = _scroll.Value;
        int viewBottom = viewTop + ClientSize.Height;
        using var brush = new SolidBrush(ForeColor);
        foreach (var line in _lines)
        {
            if (line.Y + LineH() < viewTop || line.Y > viewBottom) continue;
            foreach (var s in line.Spans)
            {
                var rc = new Rectangle(s.Rect.X, s.Rect.Y - viewTop,
                    s.Rect.Width, s.Rect.Height);
                if (ReferenceEquals(s, _hover))
                    using (var hb = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
                        g.FillRectangle(hb, rc);
                TextRenderer.DrawText(g, s.Text, Font, rc, s.Color,
                    TextFormatFlags.NoPadding | TextFormatFlags.Left
                    | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
        if (!_hasData)
            TextRenderer.DrawText(g, "No transcript — press TRANSCRIBE",
                Font, new Rectangle(8, 8, ClientSize.Width - 16, 24),
                Color.FromArgb(120, 125, 135),
                TextFormatFlags.NoPadding | TextFormatFlags.Left);
    }
}
