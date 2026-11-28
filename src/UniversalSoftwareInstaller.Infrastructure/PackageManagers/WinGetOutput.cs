using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Infrastructure.PackageManagers;

internal static partial class WinGetOutput
{
    public static IReadOnlyList<PackageMatch> ParseSearch(string output, string query)
    {
        var rows = new List<PackageMatch>();
        string? previous = null;
        int idAt = -1, versionAt = -1, matchAt = -1;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.TrimEnd() is { Length: >= 8 } separator && separator.All(ch => ch == '-'))
            {
                if (previous is not null)
                {
                    var headers = TableHeader().Matches(previous);
                    if (headers.Count >= 3)
                    {
                        idAt = MeasureColumns(previous[..headers[1].Index]);
                        versionAt = MeasureColumns(previous[..headers[2].Index]);
                        matchAt = headers.Count > 3 ? MeasureColumns(previous[..headers[3].Index]) : int.MaxValue;
                    }
                }
                continue;
            }
            if (idAt >= 0)
            {
                string id = ReadColumns(line, idAt, versionAt);
                if (IsPackageId(id))
                {
                    string name = ReadColumns(line, 0, idAt);
                    string version = ReadColumns(line, versionAt, matchAt);
                    if (name.Length > 0)
                        rows.Add(new PackageMatch(id, name, version, query));
                }
            }
            if (!string.IsNullOrWhiteSpace(line))
                previous = line;
        }
        return rows;
    }

    public static SoftwarePackage ParseDetails(string output, PackageMatch match)
    {
        string[] lines = output.Split('\n');
        int installerStart = Array.FindLastIndex(lines, line => line.TrimEnd() == "Installer:");
        string? Field(string label, int start, int end)
        {
            string prefix = label + ":";
            for (int index = start; index < end; index++)
            {
                string line = lines[index].Trim();
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return line[prefix.Length..].Trim() is { Length: > 0 } value ? value : null;
            }
            return null;
        }

        int packageEnd = installerStart >= 0 ? installerStart : lines.Length;
        string? PackageField(string label) => Field(label, 0, packageEnd);
        string? InstallerField(string label) => installerStart >= 0 ? Field(label, installerStart + 1, lines.Length) : null;

        string version = PackageField("Version") ?? match.Version;
        if (!IsVersion(version))
            throw new InvalidOperationException("WinGet did not report an exact version for this package.");

        string? url = InstallerField("Installer Url");
        if (url is not null && (!Uri.TryCreate(url, UriKind.Absolute, out Uri? address) ||
            address.Scheme != Uri.UriSchemeHttps || address.UserInfo.Length != 0))
            throw new InvalidOperationException("The catalog entry does not provide a valid HTTPS installer URL.");

        string? hash = InstallerField("Installer SHA256");
        if (hash is not null && (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)))
            throw new InvalidOperationException("The package has an invalid installer checksum.");

        string name = lines
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("Found ", StringComparison.Ordinal) &&
                line.EndsWith($"[{match.Id}]", StringComparison.OrdinalIgnoreCase)) is { } found
            ? found[6..found.LastIndexOf('[')].Trim()
            : match.Name;

        return new SoftwarePackage(match.Id, name, version, PackageField("Publisher") ?? "Publisher unavailable",
            PackageField("Description"), InstallerField("Installer Architecture"), InstallerField("Installer Type"), hash, url);
    }

    public static bool IsPackageId(string value) =>
        value.Length is > 2 and <= 128 && !value.StartsWith('-') && PackageId().IsMatch(value);

    public static bool IsVersion(string value) =>
        value.Length is > 0 and <= 128 && !value.StartsWith('-') && value is not ("Unknown" or "-") &&
        !value.Contains('…') && value.All(ch => !char.IsControl(ch));

    public static double? ParsePercentage(string line)
    {
        var match = Percent().Match(line);
        if (match.Success && int.TryParse(match.Groups[1].Value, out int percent) && percent <= 100)
            return percent;
        match = DownloadSize().Match(line);
        if (!match.Success)
            return null;

        double received = ReadSize(match.Groups[1].Value, match.Groups[2].Value);
        double total = ReadSize(match.Groups[3].Value, match.Groups[4].Value);
        return total > 0 ? Math.Min(100, 100 * received / total) : null;
    }

    private static double ReadSize(string value, string unit)
    {
        double amount = double.Parse(value.Replace(',', '.'), CultureInfo.InvariantCulture);
        return unit.ToUpperInvariant() switch
        {
            "KB" or "KIB" => amount * 1024,
            "MB" or "MIB" => amount * 1024 * 1024,
            "GB" or "GIB" => amount * 1024 * 1024 * 1024,
            _ => amount
        };
    }

    // WinGet pads columns by console display width, including double-width CJK characters.
    private static string ReadColumns(string line, int start, int end)
    {
        int column = 0, index = 0, from = -1, to = line.Length;
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (column >= start && from < 0)
                from = index;
            if (column >= end)
            {
                to = index;
                break;
            }
            column += DisplayWidth(rune.Value);
            index += rune.Utf16SequenceLength;
        }
        return from < 0 ? "" : line[from..to].Trim();
    }

    private static int MeasureColumns(string text)
    {
        int width = 0;
        foreach (Rune rune in text.EnumerateRunes())
            width += DisplayWidth(rune.Value);
        return width;
    }

    private static int DisplayWidth(int value) => value switch
    {
        >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or
        >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or
        >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD => 2,
        _ when Rune.GetUnicodeCategory(new Rune(value)) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format => 0,
        _ => 1
    };

    [GeneratedRegex(@"(?<!\S)\S+(?: \S+)*?(?= {2,}|$)")]
    private static partial Regex TableHeader();

    [GeneratedRegex("""\A[\p{L}\p{N}_+-]+(?:\.[\p{L}\p{N}_+-]+)+\z""")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"(?<!\d)(\d{1,3})\s*%")]
    private static partial Regex Percent();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*([KMG]?i?B)\s*/\s*(\d+(?:[.,]\d+)?)\s*([KMG]?i?B)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DownloadSize();
}
