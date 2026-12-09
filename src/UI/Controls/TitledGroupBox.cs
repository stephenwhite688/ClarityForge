using System.Drawing;
using System.Windows.Forms;

namespace ClarityForge.UI.Controls;

/// <summary>
/// GroupBox with a consistent, prominent title strip — every pane in the
/// workstation uses this so titles share one font, colour, and weight.
/// </summary>
public sealed class TitledGroupBox : GroupBox
{
    private static readonly Font TitleFont = new("Segoe UI Semibold", 9f);
    private static readonly Color TitleColor = Color.FromArgb(195, 203, 216);
    private static readonly Color BorderColor = Color.FromArgb(72, 82, 104);

    public TitledGroupBox()
    {
        BackColor = Color.FromArgb(20, 21, 26);
        ForeColor = Color.Gainsboro;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        // fill + border (GroupBox chrome is suppressed; we draw our own)
        using (var bg = new SolidBrush(BackColor))
            g.FillRectangle(bg, r);
        using (var pen = new Pen(BorderColor))
            g.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
        if (!string.IsNullOrEmpty(Text))
        {
            var sz = TextRenderer.MeasureText(Text, TitleFont);
            var tr = new Rectangle(10, 1, sz.Width + 10, sz.Height + 2);
            using (var bg = new SolidBrush(BackColor))
                g.FillRectangle(bg, tr);
            TextRenderer.DrawText(g, Text, TitleFont, new Point(15, 2), TitleColor);
        }
    }
}
