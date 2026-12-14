using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ClarityForge.UI;

/// <summary>Loads the ClarityForge icon for form title bars / taskbar.</summary>
internal static class AppIcon
{
    private static Icon? _icon;

    /// <summary>The app icon, or null when no asset is found.</summary>
    public static Icon? Load()
    {
        if (_icon is not null) return _icon;
        foreach (var p in Candidates())
        {
            try
            {
                if (File.Exists(p))
                {
                    _icon = new Icon(p);
                    return _icon;
                }
            }
            catch { /* try next */ }
        }
        return null;
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "Assets", "Main", "clarityforge.ico");
        yield return Path.Combine(AppContext.BaseDirectory, "clarityforge.ico");
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            yield return Path.Combine(d.FullName, "Assets", "Main", "clarityforge.ico");
    }

    /// <summary>Applies the app icon to a form when one is available.</summary>
    public static void Apply(Form form)
    {
        var icon = Load();
        if (icon is not null) form.Icon = icon;
    }
}
