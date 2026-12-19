using System.Text.RegularExpressions;

namespace StickFlash.Core;

/// <summary>
/// Parses library folder names like
/// <c>X11SSL-F (BIOS 3.6, BMC 1.74.11)</c>, <c>X10DRi-T + X10DRi (BIOS 3.4a)</c>, <c>MZ33-AR1 rev 3.x (BIOS R26)</c>.
/// </summary>
public sealed record FolderName
{
    public string Board { get; }
    public string? Revision { get; }
    public IReadOnlyList<string> Aliases { get; }
    public string? BiosVersion { get; }
    public string? BmcVersion { get; }

    public FolderName(string name)
    {
        var head = name.Trim(' ', '\t');
        string? bios = null, bmc = null;

        var open = head.LastIndexOf('(');
        if (open >= 0 && head.EndsWith(')'))
        {
            var inner = head.Substring(open + 1, head.Length - open - 2);
            foreach (var part in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var words = part.Trim(' ', '\t').Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length != 2) continue;
                var value = words[1].Trim(' ', '\t');
                switch (words[0].ToUpperInvariant())
                {
                    case "BIOS": bios = value; break;
                    case "BMC": case "IPMI": bmc = value; break;
                }
            }
            head = head[..open].Trim(' ', '\t');
        }

        string? revision = null;
        var m = Regex.Match(head, @"\s+rev\.?\s+(\S+)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            revision = m.Groups[1].Value;
            head = head[..m.Index];
        }

        Board = head;
        Revision = revision;
        Aliases = head.Split('+').Select(s => s.Trim(' ', '\t')).Where(s => s.Length > 0).ToList();
        BiosVersion = bios;
        BmcVersion = bmc;
    }
}

/// <summary>8.3-safe folder names for the stick, e.g. <c>\FW\X11SSL\V36</c>, <c>\UEFI\AR_E3C242\V250</c>.</summary>
public static class StickNames
{
    static string Clean(string s) => new(s.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
    static string Prefix(string s, int n) => s.Length <= n ? s : s[..n];

    /// <summary>Legacy (DOS) folders must stay 8 characters; UEFI folders get a vendor prefix like the NY1 stick.</summary>
    public static string BoardFolder(Vendor vendor, string board, BootMode boot = BootMode.Legacy)
    {
        var first = board.Split('+')[0];
        var bas = first.Split('-')[0];
        var cleaned = Clean(bas);
        if (boot == BootMode.Legacy) return Prefix(cleaned, 8);
        return vendor switch
        {
            Vendor.AsrockRack or Vendor.Asrock => "AR_" + Prefix(cleaned, 8),
            Vendor.Gigabyte => "GB_" + Prefix(cleaned, 8),
            Vendor.Msi => "MS_" + Prefix(cleaned, 8),
            Vendor.Supermicro => "SM_" + Prefix(cleaned, 8),
            _ => Prefix(cleaned, 8),
        };
    }

    /// <summary>DOS 8.3 name for an image: keeps it if already valid, else BOARD+VERSION like NY1 (X11SSL36.BIN).</summary>
    public static string DosImageName(string name, string board, string version)
    {
        var ext = Fs.Extension(name);
        var stem = ext.Length > 0 ? name[..(name.Length - ext.Length - 1)] : name;
        var valid = stem.Length > 0 && stem.Length <= 8 && ext.Length <= 3
            && (stem + ext).All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'));
        if (valid) return name.ToUpperInvariant();
        var v = Clean(version);
        var b = BoardFolder(Vendor.Supermicro, board, BootMode.Legacy);
        var head = Prefix(b, Math.Max(1, 8 - Math.Min(v.Length, 3)));
        return head + Prefix(v, 3) + ".BIN";
    }

    public static string VersionFolder(string version)
    {
        var cleaned = Clean(version);
        if (cleaned.Length > 0 && char.IsLetter(cleaned[0])) return Prefix(cleaned, 8);
        return "V" + Prefix(cleaned, 7);
    }
}
