using System;
using System.Drawing;
using System.Windows.Forms;

namespace ClarityForge.UI.Panels;

/// <summary>
/// Right dock: tabbed forensic inspector — live report, audit ledger,
/// file/container info, and processor parameter overrides.
/// </summary>
public sealed class InspectorPanel : TabControl
{
    public readonly TextBox Report = MakeLog();
    public readonly TextBox Audit = MakeLog();
    public readonly TextBox FileInfo = MakeLog();
    public readonly TextBox Params = new()
    {
        Dock = DockStyle.Fill, Multiline = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 8.5f),
        BackColor = Color.FromArgb(20, 21, 26), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };

    public InspectorPanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(18, 19, 24);
        ForeColor = Color.Gainsboro;
        // tabs auto-size to their captions — fixed sizing clipped them

        AddTab("Report", Report);
        AddTab("Audit", Audit);
        AddTab("File", FileInfo);
        AddTab("Params", Params);

        Params.Text =
            "Processor parameter overrides, one per line.\n" +
            "Format: <processor>.<Property> = <value>\n" +
            "e.g. dehum.FundamentalHz = 100\n" +
            "     dehiss.OverSubtraction = 3\n" +
            "     dethump.DuckFloor = 0.05\n" +
            "Processors: declip declick decrackle dethump spectralrepair\n" +
            "            tonenotch dehum dehiss dereverb comb whisper\n" +
            "            bwext loudness";
    }

    private void AddTab(string title, Control content)
    {
        var page = new TabPage(title) { BackColor = Color.FromArgb(18, 19, 24) };
        content.Dock = DockStyle.Fill;
        page.Controls.Add(content);
        TabPages.Add(page);
    }

    private static TextBox MakeLog() => new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9f),
        BackColor = Color.FromArgb(24, 25, 30), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };

    public void SetFileInfo(string text) { FileInfo.Text = text; }
    public void AppendAudit(string line)
    {
        Audit.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {line}{Environment.NewLine}");
    }
    public void SetReport(string text) { Report.Text = text; }
}
