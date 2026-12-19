using System.Text;
using System.Text.RegularExpressions;

namespace StickFlash.Core;

/// <summary>One board folder after scanning: the catalog to use (saved or drafted) plus what the scanner noticed.</summary>
public sealed class ScanResult
{
    public string Id => Folder;
    public required string Folder { get; init; }
    public required BoardCatalog Catalog { get; set; }
    /// <summary>True when the catalog came from a saved stickflash.json (your edits), false for a fresh draft.</summary>
    public bool IsSaved { get; set; }
    /// <summary>Versions the scanner found that the saved catalog does not list yet.</summary>
    public List<string> NewVersions { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> ImageCandidates { get; set; } = new();
    public List<string> Scripts { get; set; } = new();
}

public sealed class LibraryScanner
{
    public string Root { get; }
    public LibraryScanner(string root) { Root = root; }

    internal static readonly HashSet<string> SkipNames = new() { ".ds_store", "thumbs.db", "__macosx" };
    internal static readonly HashSet<string> ImageExtensions = new() { "bin", "rom", "ima" };
    internal static readonly string[] ScriptNames = { "flash.bat", "ami.bat", "ami_2.bat", "ami_1.bat", "flash.nsh", "f.nsh" };
    const long MinImageSize = 1 << 20;

    public List<ScanResult> Scan()
    {
        var results = new List<ScanResult>();
        foreach (var vendorDir in Subfolders(Root))
        {
            var vendor = EnumText.VendorFromFolder(vendorDir.Name);
            foreach (var boardDir in Subfolders(vendorDir.FullName))
            {
                var result = ScanBoard(boardDir.FullName, vendor);
                var saved = Path.Combine(boardDir.FullName, BoardCatalog.FileName);
                if (File.Exists(saved))
                {
                    try
                    {
                        var existing = CatalogStore.Load(saved);
                        var known = existing.Bios.Select(b => b.Version).ToHashSet();
                        var added = result.Catalog.Bios.Where(b => !known.Contains(b.Version)).ToList();
                        existing.Bios.AddRange(added);
                        result.Catalog = existing;
                        result.IsSaved = true;
                        result.NewVersions = added.Select(b => b.Version).ToList();
                    }
                    catch (Exception e)
                    {
                        result.Warnings.Insert(0, $"stickflash.json could not be read ({e.Message}); showing a fresh draft.");
                    }
                }
                results.Add(result);
            }
        }
        return results
            .OrderBy(r => r.Catalog.Vendor.Raw(), StringComparer.Ordinal)
            .ThenBy(r => r.Catalog.Board, StringComparer.Ordinal)
            .ToList();
    }

    // MARK: - One board

    public ScanResult ScanBoard(string folder, Vendor vendor)
    {
        var name = new FolderName(Path.GetFileName(folder));
        var files = ListFiles(folder);
        var warnings = new List<string>();

        var images = files.Where(f => ImageExtensions.Contains(Fs.Extension(f.Name).ToLowerInvariant())
                                      && f.Size >= MinImageSize && !IsBMCName(f.Name)).ToList();
        var scripts = files.Where(f => ScriptNames.Contains(f.Name.ToLowerInvariant())).ToList();
        var bmcFiles = files.Where(f => IsBMCName(f.Name) && Fs.Extension(f.Name).ToLowerInvariant() == "bin").ToList();

        var version = name.BiosVersion ?? "unknown";
        if (name.BiosVersion == null) warnings.Add("Folder name has no \"(BIOS x.y)\": version set to \"unknown\".");

        BiosEntry? entry;
        switch (vendor)
        {
            case Vendor.Supermicro: entry = SupermicroEntry(version, folder, images, scripts, warnings); break;
            case Vendor.Gigabyte: entry = GigabyteEntry(version, folder, images, scripts, warnings); break;
            case Vendor.Msi: entry = MsiEntry(version, folder, images, files, warnings); break;
            case Vendor.AsrockRack:
            case Vendor.Asrock: entry = AsrockEntry(version, folder, images, warnings); break;
            default:
                warnings.Add("Unknown vendor folder: set the recipe by hand.");
                entry = images.FirstOrDefault() is { } img
                    ? new BiosEntry { Version = version, Path = Fs.Relative(img.Dir, folder), Image = img.Name, Boot = BootMode.Uefi, Recipe = Recipe.Unknown }
                    : null;
                break;
        }

        if (entry != null)
        {
            entry.Date ??= DateFromFileName(entry.Image);
            if ((vendor == Vendor.AsrockRack || vendor == Vendor.Asrock) && Regex.IsMatch(version, @"^\d+\.\d+[A-Z]$"))
            {
                entry.Status = ReleaseStatus.Beta;
                warnings.Add($"BIOS {version} is a beta release.");
            }
        }
        else
        {
            warnings.Add("No BIOS image found (looked for .bin/.rom/.ima over 1 MB).");
        }

        var package = entry != null ? Fs.Join(folder, entry.Path) : folder;
        var bypass = BoardCheckBypassScripts(package);
        if (bypass.Count > 0)
        {
            var one = bypass.Count == 1;
            warnings.Add($"{string.Join(", ", bypass)} {(one ? "runs" : "run")} AFU with /X, which skips its check that the BIOS fits this board. StickFlash never runs {(one ? "it" : "them")} and leaves {(one ? "it" : "them")} off auto-flash sticks.");
        }

        var bmc = new List<BmcEntry>();
        if (name.BmcVersion is { } bmcVersion)
            bmc.Add(new BmcEntry { Version = bmcVersion, Path = bmcFiles.FirstOrDefault() is { } f ? Fs.Relative(f.FullPath, folder) : null });
        if (bmcFiles.FirstOrDefault() is { } bmcImage && WrongBmcChip(bmcImage.FullPath, folder) is { } wrong) warnings.Add(wrong);

        var catalog = new BoardCatalog
        {
            Vendor = vendor,
            Board = name.Board,
            Revision = name.Revision,
            Aliases = name.Aliases.ToList(),
            SmbiosMatch = name.Aliases.ToList(),
            Bios = entry != null ? new List<BiosEntry> { entry } : new List<BiosEntry>(),
            Bmc = bmc,
            BootKey = vendor.DefaultBootKey(),
            SetupKey = vendor.DefaultSetupKey(),
            PostFlash = BoardCatalog.DefaultPostFlash(vendor),
        };
        return new ScanResult
        {
            Folder = Fs.Normalize(folder),
            Catalog = catalog,
            Warnings = warnings,
            ImageCandidates = images.Select(i => Fs.Relative(i.FullPath, folder)).ToList(),
            Scripts = scripts.Select(s => Fs.Relative(s.FullPath, folder)).ToList(),
        };
    }

    /// <summary>A BMC image for one chip (AST2500) next to the maker's readme that lists another (AST2400) is the wrong download.</summary>
    internal static string? WrongBmcChip(string image, string folder)
    {
        static HashSet<string> Chips(string s) => Regex.Matches(s.ToUpperInvariant(), @"AST2\d00").Select(m => m.Value).ToHashSet();
        if (Chips(Fs.LastComponent(Fs.Normalize(image))).FirstOrDefault() is not { } mine) return null;
        List<string> readmes;
        try { readmes = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => f.ToLowerInvariant().EndsWith("software_package_readme.txt", StringComparison.Ordinal)).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        foreach (var listed in readmes.Select(r => Chips(ScriptText(r) ?? "")))
            if (listed.Count > 0 && !listed.Contains(mine))
                return $"Don't use this BMC file: it's for an {mine} chip, but the maker's readme lists an {string.Join(" or ", listed.Order())} one. Download the BMC firmware for this board again.";
        return null;
    }

    // MARK: - Vendor rules

    BiosEntry? SupermicroEntry(string version, string folder, List<FileItem> images, List<FileItem> scripts, List<string> warnings)
    {
        var bats = scripts.Where(s => Fs.Extension(s.Name).ToLowerInvariant() == "bat").ToList();
        var nshs = scripts.Where(s => Fs.Extension(s.Name).ToLowerInvariant() == "nsh").ToList();

        var useDOS = bats.Count > 0;
        var pool = useDOS ? bats : nshs;
        var script = PickScript(pool);
        if (script == null)
        {
            if (images.FirstOrDefault() is not { } image0) return null;
            warnings.Add("No vendor flash script found: set the command by hand.");
            return new BiosEntry { Version = version, Path = Fs.Relative(image0.Dir, folder), Image = image0.Name, Boot = BootMode.Uefi, Recipe = Recipe.Unknown };
        }
        if (pool.Count > 1)
        {
            var names = string.Join(", ", pool.Select(p => p.Name));
            warnings.Add($"Several vendor scripts ({names}); using {script.Name}. Check the package readme for which one fits the board's current BIOS.");
        }
        if (useDOS && nshs.Count > 0)
            warnings.Add("Package has DOS and UEFI flavors; using DOS (legacy) to match the NY1 stick.");

        var packageDir = script.Dir;
        var local = images.Where(i => Fs.SamePath(i.Dir, packageDir)).ToList();
        var image = local.FirstOrDefault() ?? images.FirstOrDefault();
        if (image == null)
        {
            warnings.Add($"Found {script.Name} but no BIOS image next to it.");
            return null;
        }
        if (local.Count == 0) warnings.Add($"BIOS image is not in the same folder as {script.Name}.");
        return new BiosEntry
        {
            Version = version,
            Path = Fs.Relative(packageDir, folder),
            Image = image.Name,
            Boot = useDOS ? BootMode.Legacy : BootMode.Uefi,
            Recipe = useDOS ? Recipe.SupermicroAfudos : Recipe.SupermicroUefi,
            Script = script.Name,
            Command = $"{script.Name} {image.Name}",
        };
    }

    BiosEntry? GigabyteEntry(string version, string folder, List<FileItem> images, List<FileItem> scripts, List<string> warnings)
    {
        // The top-level f.nsh is Gigabyte's entry point; it calls the AFU tool under SPI_UPD.
        var entryScripts = scripts.Where(s => s.Name.ToLowerInvariant() == "f.nsh")
            .OrderBy(s => s.FullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length).ToList();
        var script = entryScripts.FirstOrDefault() ?? scripts.FirstOrDefault();
        if (script == null)
        {
            warnings.Add("No f.nsh found: set the command by hand.");
            return images.FirstOrDefault() is { } i
                ? new BiosEntry { Version = version, Path = Fs.Relative(i.Dir, folder), Image = i.Name, Boot = BootMode.Uefi, Recipe = Recipe.GigabyteUefi }
                : null;
        }
        var packageDir = script.Dir;
        var found = new List<string>();
        foreach (var r in ReferencedPaths(script.FullPath))
        {
            var target = Fs.Join(packageDir, r);
            if (File.Exists(target))
            {
                if (ImageExtensions.Contains(Fs.Extension(Path.GetFileName(target)).ToLowerInvariant())) found.Add(r);
            }
            else if (!r.ToLowerInvariant().EndsWith(".rom") || !r.Contains("_G"))
            {
                // flash_G.rom is optional (guarded by "if exist" in the script).
                warnings.Add($"{script.Name} calls {r.Replace('/', '\\')}, which is not in this folder (check the vendor zip, or the stick template must supply it).");
            }
        }
        var primary = found.FirstOrDefault() ?? (images.FirstOrDefault() is { } img ? Fs.Relative(img.FullPath, packageDir) : null);
        if (primary == null) return null;
        return new BiosEntry
        {
            Version = version,
            Path = Fs.Relative(packageDir, folder),
            Image = primary,
            ExtraImages = found.Count > 1 ? found.Skip(1).ToList() : null,
            Boot = BootMode.Uefi,
            Recipe = Recipe.GigabyteUefi,
            Script = script.Name,
            Command = script.Name,
        };
    }

    BiosEntry? MsiEntry(string version, string folder, List<FileItem> images, List<FileItem> files, List<string> warnings)
    {
        if (images.FirstOrDefault() is not { } image) return null;
        warnings.Add("MSI package has no flash script: the AFUEFI flags are StickFlash defaults; confirm them against the release notes.");
        warnings.Add("Flash tool (AFUEFI64) is not in the package: the stick template must supply it.");
        string? notes = null;
        if (files.Any(f => Fs.Extension(f.Name).ToLowerInvariant() == "hpm"))
            notes = "An .hpm file is included: this BIOS can also be updated from the BMC web UI.";
        return new BiosEntry
        {
            Version = version, Path = Fs.Relative(image.Dir, folder), Image = image.Name,
            Boot = BootMode.Uefi, Recipe = Recipe.MsiAfuefi,
            Command = $"AFUEFI64.EFI {image.Name} /P /B /N /K /L", Notes = notes,
        };
    }

    BiosEntry? AsrockEntry(string version, string folder, List<FileItem> images, List<string> warnings)
    {
        if (images.FirstOrDefault() is not { } image) return null;
        if (images.Count > 1) warnings.Add($"Several images found; using {image.Name}.");
        return new BiosEntry
        {
            Version = version,
            Path = Fs.Relative(image.Dir, folder),
            Image = image.Name,
            Boot = BootMode.Uefi,
            Recipe = Recipe.AsrockrackAfuefi,
            Command = $"AfuEfix64.efi {image.Name} /P /B /N /K",
            Notes = "Flashes from the UEFI shell with AFUEFI. Instant Flash (F6 at POST) also works with the file at the stick root.",
        };
    }

    // MARK: - Helpers

    internal sealed record FileItem(string FullPath, long Size)
    {
        public string Name => Path.GetFileName(FullPath);
        public string Dir => Path.GetDirectoryName(FullPath)!;
    }

    static IEnumerable<DirectoryInfo> Subfolders(string path) =>
        new DirectoryInfo(path).EnumerateDirectories()
            .Where(d => !Fs.IsHidden(d))
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>All files under a board folder, skipping tool bundles and BMC trees that never go on a BIOS stick.</summary>
    static List<FileItem> ListFiles(string folder)
    {
        var output = new List<FileItem>();
        void Walk(DirectoryInfo dir)
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos().ToList(); } catch { return; }
            foreach (var e in entries)
            {
                if (Fs.IsHidden(e)) continue;
                var lower = e.Name.ToLowerInvariant();
                if (e is DirectoryInfo d)
                {
                    if (SkipNames.Contains(lower) || IsSkippedFolder(e.Name)) continue;
                    Walk(d);
                }
                else if (e is FileInfo f && !SkipNames.Contains(lower))
                {
                    output.Add(new FileItem(f.FullName, f.Length));
                }
            }
        }
        if (Directory.Exists(folder)) Walk(new DirectoryInfo(folder));
        return output.OrderBy(f => Fs.SortKey(f.FullPath), StringComparer.Ordinal).ToList();
    }

    internal static bool IsSkippedFolder(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.StartsWith("sum_") || lower == "tool" || lower == "biosubu" || lower == "rbu"
            || lower == "bmc" || lower.StartsWith("bmc_");
    }

    internal static bool IsBMCName(string name)
    {
        var upper = name.ToUpperInvariant();
        return upper.StartsWith("BMC_") || upper.StartsWith("REDFISH") || upper.StartsWith("IPMI");
    }

    static FileItem? PickScript(List<FileItem> scripts)
    {
        foreach (var wanted in ScriptNames)
            if (scripts.FirstOrDefault(s => s.Name.ToLowerInvariant() == wanted) is { } hit) return hit;
        return scripts.FirstOrDefault();
    }

    static readonly HashSet<string> ScriptExtensions = new() { "bat", "nsh", "cmd" };
    static readonly Regex XSwitch = new(@"(^|[\s""])/x($|[\s""])", RegexOptions.IgnoreCase);

    /// <summary>Scripts in a vendor package (forward-slash paths relative to it) that run AFU with /X. /X turns off
    /// AFU's check that the BIOS was built for this board, so StickFlash never runs these scripts itself.
    /// Comment lines and plain echo lines are ignored; skipped folders (Tool, RBU, BMC…) aren't read.</summary>
    public static List<string> BoardCheckBypassScripts(string package)
    {
        var hits = new List<string>();
        void Walk(DirectoryInfo dir)
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos().ToList(); } catch { return; }
            foreach (var e in entries)
            {
                if (Fs.IsHidden(e)) continue;
                if (e is DirectoryInfo d)
                {
                    if (!SkipNames.Contains(e.Name.ToLowerInvariant()) && !IsSkippedFolder(e.Name)) Walk(d);
                    continue;
                }
                if (!ScriptExtensions.Contains(Fs.Extension(e.Name).ToLowerInvariant())) continue;
                if (ScriptText(e.FullName) is { } text && RunsAfuWithX(text)) hits.Add(Fs.Relative(e.FullName, package));
            }
        }
        if (Directory.Exists(package)) Walk(new DirectoryInfo(package));
        return hits.OrderBy(h => h, StringComparer.Ordinal).ToList();
    }

    /// <summary>Vendor scripts come as plain text or, like Supermicro's H13 ones, as UTF-16 with a byte order mark.</summary>
    internal static string? ScriptText(string path)
    {
        try
        {
            var b = File.ReadAllBytes(path);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            try { return new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
        }
        catch { return null; }
    }

    /// <summary>True when a script line that actually runs calls an AFU tool with a bare /X switch.</summary>
    internal static bool RunsAfuWithX(string script)
    {
        foreach (var raw in script.Split('\r', '\n'))
        {
            var line = raw.Trim(' ', '\t').ToLowerInvariant();
            if (line.StartsWith('#') || line.StartsWith("::") || line == "rem" || line.StartsWith("rem ") || line.StartsWith("rem\t"))
                continue;
            // `echo afudos … /x` only prints; `echo … >> AMI2.BAT` writes a script that will run.
            if ((line.StartsWith("echo") || line.StartsWith("@echo")) && !line.Contains('>')) continue;
            if (line.Contains("afu") && XSwitch.IsMatch(line)) return true;
        }
        return false;
    }

    /// <summary>Paths a UEFI script points at: backslash paths and .rom/.bin/.efi tokens, as forward-slash relative paths.</summary>
    internal static List<string> ReferencedPaths(string scriptPath)
    {
        string text;
        try
        {
            var bytes = File.ReadAllBytes(scriptPath);
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(bytes); }
        }
        catch { return new List<string>(); }

        var refs = new List<string>();
        foreach (var line in text.Split('\r', '\n'))
        {
            var trimmed = line.Trim(' ', '\t');
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            foreach (var raw in trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var token = raw.Trim('"', '\'');
                var ext = Fs.Extension(token).ToLowerInvariant();
                if (!(token.Contains('\\') || ext is "rom" or "bin")) continue;
                if (!(ext is "rom" or "bin" or "efi") || token.Contains('%')) continue;
                var path = token.Replace('\\', '/');
                if (!refs.Contains(path)) refs.Add(path);
            }
        }
        return refs;
    }

    /// <summary>Supermicro names carry the build date: BIOS_X11SSLF-089A_20250425_3.6_STD.bin</summary>
    internal static string? DateFromFileName(string name)
    {
        var m = Regex.Match(name, @"_(20\d{2})(\d{2})(\d{2})_");
        return m.Success ? $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}" : null;
    }
}
