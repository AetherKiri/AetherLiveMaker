using LiveMaker.Media.Text;

namespace AetherLiveMaker;

internal static class GameFonts
{
    // A translation may assign different glyphs to CP932 characters. Honor a local
    // StringReloads wildcard face substitution without loading the Windows hook.
    public static string? Register(string directory, SystemFontCatalog catalog)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        string? config = null;
        foreach (var file in Directory.EnumerateFiles(directory, "*", options))
        {
            if (Path.GetFileName(file).Equals("SRL.ini", StringComparison.OrdinalIgnoreCase)) config = file;
            if (Path.GetExtension(file).ToLowerInvariant() is ".otf" or ".ttf" or ".ttc" or ".otc")
                catalog.AddFile(file);
        }
        if (config is null || new FileInfo(config).Length > 1024 * 1024) return null;
        string? family = null;
        bool inFont = false, wildcard = false;
        foreach (var raw in File.ReadLines(config))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (inFont) break;
                inFont = line.Equals("[Font.0]", StringComparison.OrdinalIgnoreCase);
            }
            if (!inFont || line.IndexOf('=', StringComparison.Ordinal) <= 0) continue;
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair[0].Equals("From", StringComparison.OrdinalIgnoreCase)) wildcard = pair[1] == "*";
            if (pair[0].Equals("To", StringComparison.OrdinalIgnoreCase)) family = pair[1];
        }
        return wildcard && !string.IsNullOrEmpty(family) && catalog.Find(family) is not null ? family : null;
    }
}
