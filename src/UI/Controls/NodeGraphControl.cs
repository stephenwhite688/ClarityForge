using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Bottom dock: the restoration chain rendered as a left-to-right node
/// graph. Each processor is a node card showing its name, enable state,
/// and post-run stats. Clicking a node toggles it in the chain; dragging
/// a node horizontally reorders the pipeline (fires
/// <see cref="ChainReordered"/>). Dragging empty space pans the strip.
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
    /// <summary>Fired after a node drag commits a new chain order.</summary>
    public event Action? ChainReordered;

    private readonly List<NodeInfo> _nodes = new();
    private int _nodeW = 150, _nodeH = 64, _gap = 26, _rowGap = 14;
    private const int MinNodeW = 88;

    /// <summary>Columns per row — fills width first, then balances so rows
    /// are even (18 nodes → 9+9, not 11+7).</summary>
    private int Cols
    {
        get
        {
            if (_nodes.Count == 0 || Width <= 0) return Math.Max(1, _nodes.Count);
            int maxCols = Math.Clamp((Width - _gap) / (MinNodeW + _gap), 1, _nodes.Count);
            int rows = (_nodes.Count + maxCols - 1) / maxCols;
            return (_nodes.Count + rows - 1) / rows;
        }
    }

    private int Rows => _nodes.Count == 0 ? 0 : (_nodes.Count + Cols - 1) / Cols;

    /// <summary>Effective node height — shrinks if many rows are needed.</summary>
    private int NodeH
    {
        get
        {
            if (Rows == 0 || Height <= 0) return _nodeH;
            return Math.Clamp((Height - 16 - _rowGap * (Rows - 1)) / Rows, 40, _nodeH);
        }
    }

    /// <summary>Effective node width — fills the columns evenly.</summary>
    private int NodeW
    {
        get
        {
            if (_nodes.Count == 0 || Width <= 0) return _nodeW;
            int cols = Cols;
            return Math.Clamp((Width - _gap * (cols + 1)) / cols, 70, _nodeW);
        }
    }

    private int BlockTop
    {
        get
        {
            int total = Rows * NodeH + Math.Max(0, Rows - 1) * _rowGap;
            return Math.Max(4, (Height - total) / 2);
        }
    }

    private Rectangle SlotRect(int i)
    {
        int c = i % Cols, r = i / Cols;
        return new Rectangle(_gap + c * (NodeW + _gap) - _scrollX,
            BlockTop + r * (NodeH + _rowGap), NodeW, NodeH);
    }
    private int _scrollX;
    private bool _dragging;
    private Point _dragStart;
    private int _dragScroll;
    private int _pressIdx = -1;          // node under mouse-down (-1 = none/empty)
    private Point _pressPos;
    private bool _nodeDragging;          // reorder drag in progress
    private int _dropIndex = -1;         // insertion slot for indicator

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

    private int ContentWidth => Cols * (NodeW + _gap) + _gap;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        NodeInfo? prev = null;
        int prevIdx = -1;
        for (int i = 0; i < _nodes.Count; i++)
        {
            var n = _nodes[i];
            var rect = SlotRect(i);
            DrawNode(g, n, rect);
            // patch cable only between horizontally adjacent nodes (same row)
            if (prev != null && i % Cols != 0 && prevIdx == i - 1)
            {
                int x0 = rect.Left - _gap, x1 = rect.Left;
                int y = rect.Top + rect.Height / 2;
                using var cablePen = new Pen(n.Enabled ? Color.FromArgb(60, 140, 200) : Color.FromArgb(50, 55, 65), 2f);
                g.DrawBezier(cablePen, x0, y, x0 + _gap / 2, y, x1 - _gap / 2, y, x1, y);
            }
            prev = n;
            prevIdx = i;
        }

        // insertion indicator while reordering — outline the target slot
        if (_nodeDragging && _dropIndex >= 0 && _dropIndex < _nodes.Count)
        {
            var r = SlotRect(_dropIndex);
            using var pen = new Pen(Color.FromArgb(120, 220, 255), 2f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
        }

        // strip label — same bold tag style as the canvas strips
        using (var tagFont = new Font(Font, FontStyle.Bold))
            TextRenderer.DrawText(g, "PROCESSOR CHAIN", tagFont, new Point(6, 4),
                Color.FromArgb(170, 190, 235), Color.FromArgb(13, 14, 18));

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
        if (e.Button != MouseButtons.Left) return;
        Capture = true;
        int idx = HitNode(e.X, e.Y);
        if (idx >= 0)
        {
            // defer the enable-toggle until MouseUp so a drag can reorder
            _pressIdx = idx;
            _pressPos = e.Location;
        }
        else
        {
            _dragging = true;
            _dragStart = e.Location;
            _dragScroll = _scrollX;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_nodeDragging)
        {
            _dropIndex = DropIndexAt(e.X, e.Y);
            Cursor = Cursors.SizeWE;
            Invalidate();
        }
        else if (_pressIdx >= 0 &&
                 Math.Abs(e.X - _pressPos.X) + Math.Abs(e.Y - _pressPos.Y) > 5)
        {
            _nodeDragging = true;
            _dropIndex = DropIndexAt(e.X, e.Y);
            Cursor = Cursors.SizeWE;
            Invalidate();
        }
        else if (_dragging)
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
        Capture = false;
        if (_nodeDragging)
        {
            CommitReorder();
        }
        else if (_pressIdx >= 0 && e.Button == MouseButtons.Left)
        {
            var n = _nodes[_pressIdx];
            n.Enabled = !n.Enabled;
            NodeToggled?.Invoke(n.Key, n.Enabled);
            Invalidate();
        }
        _nodeDragging = false;
        _dropIndex = -1;
        _pressIdx = -1;
        _dragging = false;
        Invalidate();
    }

    /// <summary>Insertion slot under the cursor — maps view position to the
    /// nearest grid cell's flat node index.</summary>
    private int DropIndexAt(int viewX, int viewY)
    {
        int col = (int)Math.Floor((viewX + _scrollX - _gap) / (double)(NodeW + _gap));
        int row = (int)Math.Floor((viewY - BlockTop) / (double)(NodeH + _rowGap));
        col = Math.Clamp(col, 0, Cols - 1);
        row = Math.Clamp(row, 0, Math.Max(0, Rows - 1));
        return Math.Clamp(row * Cols + col, 0, _nodes.Count);
    }

    private void CommitReorder()
    {
        int from = _pressIdx;
        if (from < 0 || _dropIndex < 0) return;
        int insertAt = _dropIndex - (_dropIndex > from ? 1 : 0);
        if (insertAt == from || insertAt < 0 || insertAt >= _nodes.Count) return;
        var node = _nodes[from];
        _nodes.RemoveAt(from);
        _nodes.Insert(insertAt, node);
        ChainReordered?.Invoke();
    }

    private int HitNode(int x, int y)
    {
        for (int i = 0; i < _nodes.Count; i++)
            if (SlotRect(i).Contains(x, y)) return i;
        return -1;
    }
}
