using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Bottom dock: the restoration chain rendered as a left-to-right node
/// graph. Each processor is a node card showing its name, enable state,
/// and post-run stats. Clicking a node toggles it in the chain; clicking
/// the stats line cycles detail. Patch-cable styling is decorative for
/// v1 — order is fixed by the pipeline.
/// </summary>
public sealed class NodeGraphControl : Control
{
    public sealed class NodeInfo
    {
        public required string Key;
        public required string Title;
        public string Stats = "";
        public bool Enabled;
        public Color Tint = Color.Gray;
    }

    public event Action<string, bool>? NodeToggled;

    private readonly List<NodeInfo> _nodes = new();
    private int _nodeW = 150, _nodeH = 64, _gap = 26;
    private int _scrollX;
    private bool _dragging;
    private Point _dragStart;
    private int _dragScroll;

    public NodeGraphControl()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(16, 17, 22);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        MouseWheel += (_, e) =>
        {
            _scrollX = Math.Clamp(_scrollX - e.Delta / 2, 0, Math.Max(0, ContentWidth - Width));
            Invalidate();
        };
    }

    public IReadOnlyList<NodeInfo> Nodes => _nodes;

    public void SetChain(IEnumerable<(string Key, string Title, bool Enabled)> items)
    {
        _nodes.Clear();
        foreach (var (key, title, enabled) in items)
            _nodes.Add(new NodeInfo { Key = key, Title = title, Enabled = enabled });
        Invalidate();
    }

    public void SetNodeStats(string key, string stats, bool? enabled = null)
    {
        var n = _nodes.Find(x => x.Key == key);
        if (n == null) return;
        n.Stats = stats;
        if (enabled.HasValue) n.Enabled = enabled.Value;
        Invalidate();
    }

    public void ClearStats()
    {
        foreach (var n in _nodes) n.Stats = "";
        Invalidate();
    }

    public bool IsEnabled(string key) => _nodes.Find(x => x.Key == key)?.Enabled ?? false;

    private int ContentWidth => _nodes.Count * (_nodeW + _gap) + _gap;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        int x = _gap - _scrollX;
        NodeInfo? prev = null;
        foreach (var n in _nodes)
        {
            var rect = new Rectangle(x, 10, _nodeW, _nodeH);
            DrawNode(g, n, rect);
            if (prev != null)
            {
                // patch cable: bezier between nodes
                int x0 = x - _gap + _nodeW, x1 = x;
                int y = 10 + _nodeH / 2;
                using var cablePen = new Pen(n.Enabled ? Color.FromArgb(60, 140, 200) : Color.FromArgb(50, 55, 65), 2f);
                g.DrawBezier(cablePen, x0, y, x0 + _gap / 2, y, x1 - _gap / 2, y, x1, y);
            }
            prev = n;
            x += _nodeW + _gap;
        }

        // right-edge fade hint if scrollable
        if (ContentWidth - _scrollX > Width)
        {
            using var fade = new SolidBrush(Color.FromArgb(120, BackColor));
            g.FillRectangle(fade, Width - 30, 0, 30, Height);
        }
    }

    private void DrawNode(Graphics g, NodeInfo n, Rectangle r)
    {
        Color border = n.Enabled ? Color.FromArgb(90, 170, 255) : Color.FromArgb(60, 65, 78);
        Color fill = n.Enabled ? Color.FromArgb(30, 40, 58) : Color.FromArgb(24, 25, 32);
        using var path = RoundedRect(r, 8);
        using (var br = new SolidBrush(fill)) g.FillPath(br, path);
        using (var pen = new Pen(border, n.Enabled ? 2f : 1f)) g.DrawPath(pen, path);

        // header strip
        var head = new Rectangle(r.X, r.Y, r.Width, 20);
        using (var hb = new SolidBrush(Color.FromArgb(n.Enabled ? 46 : 34, n.Enabled ? 78 : 38, n.Enabled ? 140 : 52)))
            g.FillRectangle(hb, head);

        TextRenderer.DrawText(g, n.Title, new Font(Font.FontFamily, 7.5f, FontStyle.Bold),
            new Rectangle(r.X + 6, r.Y + 2, r.Width - 12, 16),
            n.Enabled ? Color.White : Color.Gray,
            TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);

        // body: enable dot + stats
        bool on = n.Enabled;
        using (var dot = new SolidBrush(on ? Color.FromArgb(90, 220, 130) : Color.FromArgb(90, 90, 100)))
            g.FillEllipse(dot, r.X + 8, r.Y + 28, 10, 10);
        TextRenderer.DrawText(g, on ? "ENABLED" : "bypassed", Font,
            new Point(r.X + 24, r.Y + 27), on ? Color.FromArgb(140, 230, 160) : Color.Gray);

        if (!string.IsNullOrEmpty(n.Stats))
            TextRenderer.DrawText(g, n.Stats, Font,
                new Rectangle(r.X + 6, r.Y + 42, r.Width - 12, r.Height - 46),
                Color.FromArgb(190, 200, 215),
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
    }

    private static GraphicsPath RoundedRect(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitNode(e.X, e.Y);
            if (idx >= 0)
            {
                var n = _nodes[idx];
                n.Enabled = !n.Enabled;
                NodeToggled?.Invoke(n.Key, n.Enabled);
                Invalidate();
            }
            else
            {
                _dragging = true;
                _dragStart = e.Location;
                _dragScroll = _scrollX;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            _scrollX = Math.Clamp(_dragScroll - (e.X - _dragStart.X),
                0, Math.Max(0, ContentWidth - Width));
            Invalidate();
        }
        else
        {
            int idx = HitNode(e.X, e.Y);
            Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    private int HitNode(int x, int y)
    {
        int nx = x + _scrollX - _gap;
        if (nx < 0) return -1;
        int idx = nx / (_nodeW + _gap);
        int within = nx % (_nodeW + _gap);
        if (idx >= _nodes.Count || within > _nodeW) return -1;
        if (y < 10 || y > 10 + _nodeH) return -1;
        return idx;
    }
}
