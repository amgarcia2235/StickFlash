using System.Diagnostics;
using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The library window's state. Lives on the UI thread; slow work runs on the thread pool.</summary>
sealed class LibraryModel
{
    readonly AppSettings _settings = AppSettings.Load();

    /// <summary>Anything changed: views redraw.</summary>
    public event Action? Changed;
    public event Action<string>? Error;

    public string Root { get; private set; }
    public List<ScanResult> Results { get; private set; } = new();
    public string? Selection { get; private set; }
    public string SearchText { get; private set; } = "";
    public bool IsScanning { get; private set; }
    public bool HasScanned { get; private set; }
    /// <summary>Boards edited in the app but not yet saved to stickflash.json.</summary>
    public HashSet<string> Dirty { get; } = new();
    /// <summary>Versions whose BIOS image isn't in the folder, as of the last scan or edit.</summary>
    readonly HashSet<string> _missing = new();
    /// <summary>Boards with a maker's step before flashing: their corner shows "!" instead of "i".</summary>
    public HashSet<string> ReadFirst { get; } = new();
    /// <summary>Goes up after every scan and edit, so the stick plan knows to be worked out again.</summary>
    public int Generation { get; private set; }

    public bool AllowDiskImages
    {
        get => _settings.AllowDiskImages;
        set { _settings.AllowDiskImages = value; _settings.Save(); Notify(); }
    }

    public LibraryModel()
    {
        Root = _settings.LibraryPath ?? AppSettings.DefaultLibrary;
    }

    void Notify() => Changed?.Invoke();

    public static string Key(ScanResult r, string version) => r.Id + "#" + version;

    public bool LibraryExists => Directory.Exists(Root);

    public List<ScanResult> Filtered
    {
        get
        {
            var q = SearchText.Trim().ToLowerInvariant();
            if (q.Length == 0) return Results;
            return Results.Where(r =>
                new[] { r.Catalog.Board, r.Catalog.Vendor.Raw() }.Concat(r.Catalog.Aliases).Concat(r.Catalog.Bios.Select(b => b.Version))
                    .Any(s => s.ToLowerInvariant().Contains(q))).ToList();
        }
    }

    public List<(Vendor Vendor, List<ScanResult> Boards)> Grouped
    {
        get
        {
            var filtered = Filtered;
            return EnumText.AllVendors
                .Select(v => (v, filtered.Where(r => r.Catalog.Vendor == v).ToList()))
                .Where(g => g.Item2.Count > 0).ToList();
        }
    }

    public ScanResult? Selected => Results.FirstOrDefault(r => r.Id == Selection);

    public void Select(string? id) { if (Selection != id) { Selection = id; Notify(); } }
    public void Search(string text) { if (SearchText != text) { SearchText = text; Notify(); } }

    // MARK: Scanning

    public async void Scan()
    {
        if (IsScanning) return;
        IsScanning = true;
        Notify();
        var root = Root;
        try
        {
            var found = await Task.Run(() => new LibraryScanner(root).Scan());
            Results = found;
            Dirty.Clear();
            _missing.Clear();
            ReadFirst.Clear();
            found.ForEach(CheckFiles);
            if (Selection is { } s && !found.Any(r => r.Id == s)) Selection = null;
        }
        catch (Exception e)
        {
            Results = new List<ScanResult>();
            if (LibraryExists) Error?.Invoke($"Could not read {root}: {e.Message}");
        }
        IsScanning = false;
        HasScanned = true;
        Generation++;
        Notify();
    }

    public void SetRoot(string path)
    {
        Root = path;
        _settings.LibraryPath = path;
        _settings.Save();
        Selection = null;
        Scan();
    }

    public void CheckFiles(ScanResult result)
    {
        var steps = result.Catalog.Bios.Any(e => VendorSteps.Read(Fs.Join(result.Folder, e.Path), Array.Empty<string>()).Before.Count > 0);
        if (steps) ReadFirst.Add(result.Id); else ReadFirst.Remove(result.Id);
        foreach (var e in result.Catalog.Bios)
            if (e.ImageMissing(result.Folder)) _missing.Add(Key(result, e.Version)); else _missing.Remove(Key(result, e.Version));
    }

    public bool IsMissing(ScanResult r, BiosEntry e) => _missing.Contains(Key(r, e.Version));

    /// <summary>No BIOS here at all, or an image that has gone.</summary>
    public bool CantUse(ScanResult r) => r.Catalog.Bios.Count == 0 || r.Catalog.Bios.Any(e => IsMissing(r, e));

    // MARK: Editing

    public void Update(string id, BoardCatalog catalog)
    {
        var r = Results.FirstOrDefault(x => x.Id == id);
        if (r == null || r.Catalog.SameAs(catalog)) return;
        r.Catalog = catalog;
        Dirty.Add(id);
        CheckFiles(r);
        Generation++;
        Notify();
    }

    public void Save(string id)
    {
        var r = Results.FirstOrDefault(x => x.Id == id);
        if (r == null) return;
        try
        {
            CatalogStore.Save(r.Catalog, r.Folder);
            r.IsSaved = true;
            r.NewVersions = new List<string>();
            Dirty.Remove(id);
            Notify();
        }
        catch (Exception e)
        {
            Error?.Invoke($"Could not save stickflash.json: {e.Message}");
        }
    }

    public static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch { }
    }
}
