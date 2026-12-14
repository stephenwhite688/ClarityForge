using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ClarityForge.UI;

/// <summary>
/// Help window: the built-in user manual (chaptered, fully indexed) with
/// live word/phrase search, plus an About pane with product name, icon
/// and support contact. Opened from the HELP button beside LOCK.
/// </summary>
public sealed class HelpForm : Form
{
    private const int SidebarWidth = 260;

    private readonly TextBox _search = new()
    {
        Dock = DockStyle.Top, Height = 28,
        BackColor = Color.FromArgb(30, 32, 40), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 9.5f),
    };
    private readonly Label _searchCaption = new()
    {
        Text = "SEARCH MANUAL", Dock = DockStyle.Top, Height = 20,
        ForeColor = Color.FromArgb(140, 150, 165),
        Font = new Font("Segoe UI", 8f, FontStyle.Bold),
        TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0),
    };
    private readonly ListBox _index = new()
    {
        Dock = DockStyle.Fill, IntegralHeight = false,
        BackColor = Color.FromArgb(20, 21, 26), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 9f),
    };
    private readonly Label _indexCaption = new()
    {
        Text = "CONTENTS", Dock = DockStyle.Top, Height = 20,
        ForeColor = Color.FromArgb(140, 150, 165),
        Font = new Font("Segoe UI", 8f, FontStyle.Bold),
        TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0),
    };
    private readonly RichTextBox _content = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(24, 25, 30), ForeColor = Color.FromArgb(205, 210, 220),
        Font = new Font("Segoe UI", 9.5f), DetectUrls = false,
    };
    private readonly Panel _about = new() { Dock = DockStyle.Fill, Visible = false, BackColor = Color.FromArgb(24, 25, 30) };
    private readonly Label _status = new()
    {
        Dock = DockStyle.Bottom, Height = 22, AutoEllipsis = true,
        ForeColor = Color.FromArgb(150, 160, 175),
        Font = new Font("Segoe UI", 8.5f), TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 0, 0),
    };

    private readonly List<NavItem> _browseItems = new();
    private readonly Dictionary<string, int> _sectionPos = new(StringComparer.Ordinal);
    private string _query = "";

    private sealed class NavItem
    {
        public required string Label { get; init; }
        public ManualContent.Chapter? Chapter { get; init; }
        public int ChapterIndex { get; init; } = -1;
        public ManualContent.Section? Section { get; init; }
        public int SectionIndex { get; init; } = -1;
        public bool IsAbout { get; init; }
        public override string ToString() => Label;
    }

    public HelpForm()
    {
        Text = "ClarityForge Help";
        Width = 1020;
        Height = 680;
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 25, 30);
        ForeColor = Color.Gainsboro;
        AppIcon.Apply(this);
        ShowInTaskbar = true;

        BuildLayout();
        BuildBrowseIndex();
        BuildAbout();
        ShowNode(_browseItems[0]);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

        var side = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));   // CONTENTS caption
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));   // SEARCH caption
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));   // search box
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // index
        side.Controls.Add(_indexCaption, 0, 0);
        side.Controls.Add(_searchCaption, 0, 1);
        side.Controls.Add(_search, 0, 2);
        side.Controls.Add(_index, 0, 3);
        root.Controls.Add(side, 0, 0);
        root.SetRowSpan(side, 1);

        var right = new Panel { Dock = DockStyle.Fill };
        _content.Parent = right;
        right.Controls.Add(_content);
        right.Controls.Add(_about);
        root.Controls.Add(right, 1, 0);
        root.Controls.Add(_status, 1, 1);
        Controls.Add(root);

        _search.TextChanged += (_, _) => RefreshIndex();
        _index.SelectedIndexChanged += (_, _) =>
        {
            if (_index.SelectedItem is NavItem item) ShowNode(item);
        };
    }

    // ================= index =================

    private void BuildBrowseIndex()
    {
        _browseItems.Add(new NavItem { Label = "★ About ClarityForge", IsAbout = true });
        for (int c = 0; c < ManualContent.Chapters.Count; c++)
        {
            var ch = ManualContent.Chapters[c];
            _browseItems.Add(new NavItem { Label = $"▸ {ch.Title}", Chapter = ch, ChapterIndex = c });
            for (int s = 0; s < ch.Sections.Count; s++)
            {
                var sec = ch.Sections[s];
                _browseItems.Add(new NavItem
                {
                    Label = $"    · {sec.Heading}",
                    Chapter = ch, ChapterIndex = c,
                    Section = sec, SectionIndex = s,
                });
            }
        }
        _index.Items.AddRange(_browseItems.Cast<object>().ToArray());
        _index.SelectedIndex = 0;
    }

    private void RefreshIndex()
    {
        _query = _search.Text.Trim();
        if (_query.Length == 0)
        {
            _index.Items.Clear();
            _index.Items.AddRange(_browseItems.Cast<object>().ToArray());
            _status.Text = $"{ManualContent.Chapters.Count} chapters, {_browseItems.Count - 1} sections indexed";
            return;
        }

        var hits = new List<(int Rank, int Order, NavItem Item)>();
        int order = 0;
        for (int c = 0; c < ManualContent.Chapters.Count; c++)
        {
            var ch = ManualContent.Chapters[c];
            if (Contains(ch.Title))
                hits.Add((0, order++, new NavItem
                {
                    Label = $"{ch.Title} — chapter",
                    Chapter = ch, ChapterIndex = c,
                }));
            for (int s = 0; s < ch.Sections.Count; s++)
            {
                var sec = ch.Sections[s];
                bool headHit = Contains(sec.Heading);
                int bodyIdx = sec.Body.IndexOf(_query, StringComparison.OrdinalIgnoreCase);
                if (!headHit && bodyIdx < 0) continue;
                string snippet = Snippet(sec.Body, bodyIdx);
                hits.Add((headHit ? 0 : 1, order++, new NavItem
                {
                    Label = $"{ch.Title} › {sec.Heading}{(snippet.Length > 0 ? "  —  " + snippet : "")}",
                    Chapter = ch, ChapterIndex = c,
                    Section = sec, SectionIndex = s,
                }));
            }
        }

        _index.Items.Clear();
        foreach (var h in hits.OrderBy(h => h.Rank).ThenBy(h => h.Order).Take(80))
            _index.Items.Add(h.Item);
        _status.Text = hits.Count == 0
            ? $"No matches for \"{_query}\""
            : $"{hits.Count} match{(hits.Count == 1 ? "" : "es")} for \"{_query}\"" +
              (hits.Count > 80 ? " (showing first 80)" : "");
    }

    private bool Contains(string text) =>
        text.Contains(_query, StringComparison.OrdinalIgnoreCase);

    private static string Snippet(string body, int matchIndex)
    {
        if (matchIndex < 0) return "";
        int start = Math.Max(0, matchIndex - 30);
        int len = Math.Min(body.Length - start, 90);
        string s = body.Substring(start, len).Replace('\n', ' ').Trim();
        return (start > 0 ? "…" : "") + s + (start + len < body.Length ? "…" : "");
    }

    // ================= rendering =================

    private void ShowNode(NavItem item)
    {
        if (item.IsAbout)
        {
            _about.Visible = true;
            _content.Visible = false;
            _status.Text = "About";
            return;
        }
        if (item.Chapter is null) return;

        _about.Visible = false;
        _content.Visible = true;
        _sectionPos.Clear();
        RenderChapter(item.Chapter, item.ChapterIndex);

        if (item.Section is not null)
        {
            string key = $"{item.ChapterIndex}:{item.SectionIndex}";
            if (_sectionPos.TryGetValue(key, out int pos))
            {
                _content.SelectionStart = pos;
                _content.SelectionLength = item.Section.Heading.Length + 2;
                _content.ScrollToCaret();
            }
        }
        else
        {
            _content.SelectionStart = 0;
            _content.SelectionLength = 0;
            _content.ScrollToCaret();
        }
        _status.Text = item.Section is null
            ? item.Chapter.Title
            : $"{item.Chapter.Title} › {item.Section.Heading}";
    }

    private void RenderChapter(ManualContent.Chapter ch, int chapterIndex)
    {
        var bodyFont = new Font("Segoe UI", 9.5f);
        var headFont = new Font("Segoe UI Semibold", 12f);
        var subFont = new Font("Segoe UI Semibold", 10f);
        try
        {
            Append(headFont, Color.FromArgb(120, 220, 255), ch.Title + "\n\n");
            if (ch.Intro.Length > 0)
                Append(bodyFont, Color.FromArgb(185, 195, 210), ch.Intro + "\n\n");
            for (int s = 0; s < ch.Sections.Count; s++)
            {
                var sec = ch.Sections[s];
                _sectionPos[$"{chapterIndex}:{s}"] = _content.TextLength;
                Append(subFont, Color.FromArgb(150, 225, 180), sec.Heading + "\n");
                Append(bodyFont, Color.FromArgb(205, 210, 220), sec.Body + "\n\n");
            }
        }
        finally
        {
            bodyFont.Dispose(); headFont.Dispose(); subFont.Dispose();
        }
    }

    private void Append(Font font, Color color, string text)
    {
        _content.SelectionStart = _content.TextLength;
        _content.SelectionLength = 0;
        _content.SelectionFont = font;
        _content.SelectionColor = color;
        _content.AppendText(text);
        _content.SelectionFont = _content.Font;
        _content.SelectionColor = _content.ForeColor;
    }

    // ================= about =================

    private void BuildAbout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Padding = new Padding(28), BackColor = Color.FromArgb(24, 25, 30),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var pic = new PictureBox
        {
            SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
        };
        var icon = LoadIcon();
        if (icon is not null) pic.Image = icon;
        layout.Controls.Add(pic, 0, 0);

        var info = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoSize = false,
            BackColor = Color.FromArgb(24, 25, 30), Padding = new Padding(8, 18, 0, 0),
        };
        info.Controls.Add(new Label
        {
            Text = ManualContent.ProductName, AutoSize = true,
            Font = new Font("Segoe UI Semibold", 20f),
            ForeColor = Color.FromArgb(120, 220, 255),
        });
        info.Controls.Add(new Label
        {
            Text = ManualContent.ProductTagline, AutoSize = true,
            Font = new Font("Segoe UI", 11f), ForeColor = Color.FromArgb(170, 180, 195),
            Padding = new Padding(0, 2, 0, 14),
        });
        info.Controls.Add(new Label
        {
            Text = $"Version {Application.ProductVersion}", AutoSize = true,
            ForeColor = Color.FromArgb(150, 160, 175),
        });
        info.Controls.Add(new Label
        {
            Text = "Audio forensic analysis & restoration for Windows", AutoSize = true,
            ForeColor = Color.FromArgb(150, 160, 175), Padding = new Padding(0, 2, 0, 0),
        });
        info.Controls.Add(new Label
        {
            Text = "Support", AutoSize = true, ForeColor = Color.FromArgb(150, 160, 175),
            Padding = new Padding(0, 18, 0, 0),
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
        });
        var mail = new LinkLabel
        {
            Text = ManualContent.SupportEmail, AutoSize = true,
            LinkColor = Color.FromArgb(120, 220, 255),
            ActiveLinkColor = Color.White, VisitedLinkColor = Color.FromArgb(120, 220, 255),
            Font = new Font("Segoe UI", 10f), Padding = new Padding(0, 2, 0, 0),
        };
        mail.LinkClicked += (_, _) =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = $"mailto:{ManualContent.SupportEmail}", UseShellExecute = true,
            });
        info.Controls.Add(mail);
        info.Controls.Add(new Label
        {
            Text = $"© {DateTime.Now.Year} {ManualContent.ProductName}", AutoSize = true,
            ForeColor = Color.FromArgb(120, 130, 145), Padding = new Padding(0, 14, 0, 0),
        });
        layout.Controls.Add(info, 1, 0);
        _about.Controls.Add(layout);
    }

    private static Image? LoadIcon()
    {
        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "clarityforge.png") };
        // dev layout: walk ancestors looking for src\UI\Assets\Main\clarityforge.png
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            candidates.Add(Path.Combine(d.FullName, "Assets", "Main", "clarityforge.png"));
        foreach (var p in candidates.Distinct())
        {
            try { if (File.Exists(p)) return Image.FromFile(p); }
            catch { /* try next */ }
        }
        return null;
    }
}
