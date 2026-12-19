using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StickFlash.Core;

public enum WritePhase { Checking, Erasing, Copying, Verifying, Finishing }

public static class WritePhaseText
{
    public static readonly WritePhase[] All = Enum.GetValues<WritePhase>();

    public static string Title(this WritePhase p) => p switch
    {
        WritePhase.Checking => "Check source files",
        WritePhase.Erasing => "Erase and write boot template",
        WritePhase.Copying => "Copy firmware and tools",
        WritePhase.Verifying => "Verify every file",
        _ => "Clean up and eject",
    };
}

/// <param name="Fraction">0…1 within the phase; null while a step can't report progress (the raw template write).</param>
public sealed record WriteEvent(WritePhase Phase, string Message, double? Fraction, bool IsMilestone);

public sealed record WriteReport(DiskInfo Disk, int FilesVerified, long BytesCopied, bool Ejected);

/// <summary>Erases a disk and writes a planned stick. Every file is re-read and hash-checked before eject.</summary>
public sealed class StickWriter
{
    public bool AllowDiskImage { get; init; }
    public bool Eject { get; init; } = true;
    public string Template { get; init; } = StickTemplate.DefaultPath;

    public StickWriter(bool allowDiskImage = false, bool eject = true)
    {
        AllowDiskImage = allowDiskImage;
        Eject = eject;
    }

    /// <summary>Convenience for the command line: plain log lines.</summary>
    public WriteReport WriteWithLog(StickPlan plan, string identifier, Action<string> log, DiskInfo? expecting = null) =>
        Write(plan, identifier, (WriteEvent e) => { if (e.Fraction == null || e.IsMilestone) log(e.Message); }, expecting);

    /// <param name="expecting">The disk the person confirmed. The write stops if the identifier no longer names
    /// that device, at the start and again right before erasing.</param>
    public WriteReport Write(StickPlan plan, string identifier, Action<WriteEvent> events, DiskInfo? expecting = null)
    {
        if (plan.Blockers.Count > 0) throw new StickError(StickErrorKind.Blocked, plan.Blockers);
        var disk = Disks.Info(identifier);
        if (expecting != null) RequireSameDevice(disk, expecting);
        void Emit(WritePhase phase, string message, double? fraction = null, bool milestone = false) =>
            events(new WriteEvent(phase, message, fraction, milestone));

        // 1. Hash every source before touching the disk.
        Emit(WritePhase.Checking, $"Checking {plan.Copies.Count} source files…", milestone: true);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        var sources = plan.Copies.Where(c => !c.FromStick).ToList();
        for (var i = 0; i < sources.Count; i++)
        {
            var c = sources[i];
            if (!File.Exists(c.Source)) throw new StickError(StickErrorKind.Blocked, new[] { $"Missing: {c.Source}" });
            expected[c.Dest] = Hashing.Sha256(c.Source);
            Emit(WritePhase.Checking, $"Checked {Path.GetFileName(c.Source)}", (double)(i + 1) / Math.Max(sources.Count, 1));
        }

        // 2. Erase and lay down the bootable template.
        if (!File.Exists(Template)) throw new StickError(StickErrorKind.Template, "No boot template yet: build it from the NY1 image first.");
        var size = new FileInfo(Template).Length;
        // Hashing the sources can take a while: look at the disk again now, in case the stick was swapped.
        var current = Disks.Info(identifier);
        RequireSameDevice(current, disk);
        Disks.CheckWritable(current, Math.Max(size, plan.TotalBytes), AllowDiskImage);
        Emit(WritePhase.Erasing, $"Erasing {disk.Title} and writing the boot template ({Fs.FormatBytes(size)})…", milestone: true);
        RawWriter.WriteTemplate(Template, disk, AllowDiskImage);
        var root = Disks.MountPoint(disk.Number);
        Emit(WritePhase.Erasing, $"Template written, mounted at {root}", 1, milestone: true);

        // 3. Copy files and write generated files.
        Emit(WritePhase.Copying, $"Copying {plan.Copies.Count} files…", 0, milestone: true);
        long bytes = 0;
        for (var i = 0; i < plan.Copies.Count; i++)
        {
            var c = plan.Copies[i];
            var dest = Fs.Join(root, c.Dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var src = c.FromStick ? Fs.Join(root, c.Source) : c.Source;
            if (c.FromStick) expected[c.Dest] = Hashing.Sha256(src);
            try { File.Copy(src, dest, overwrite: true); }
            catch (Exception e) { throw new StickError(StickErrorKind.Disk, $"Copy failed for {c.Dest}: {e.Message}"); }
            bytes += new FileInfo(dest).Length;
            Emit(WritePhase.Copying, $"Copied {c.Dest}", (double)(i + 1) / Math.Max(plan.Copies.Count, 1));
        }
        var generatedData = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var g in plan.Generated)
        {
            var dest = Fs.Join(root, g.Dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, g.Data);
            generatedData[g.Dest] = g.Data;
        }
        var manifest = new Manifest
        {
            Created = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Mode = plan.Mode.Raw(),
            Boards = plan.Boards,
            Files = expected.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new ManifestFile { Path = kv.Key, Sha256 = kv.Value }).ToList(),
        };
        var manifestData = JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson);
        File.WriteAllBytes(Path.Combine(root, "STICKFLASH.JSON"), manifestData);
        generatedData["STICKFLASH.JSON"] = manifestData;
        Volumes.Flush(root);

        // 4. Verify by reading everything back from the stick itself. Dismounting drops what Windows cached
        //    while writing; without it the check would read memory, not the stick.
        var total = expected.Count + generatedData.Count;
        Emit(WritePhase.Verifying, "Remounting the stick to read it back…", 0, milestone: true);
        if (!Volumes.Remount(root))
            throw new StickError(StickErrorKind.Verify, new[] { $"Could not dismount {root} to read the stick back. Close any window showing the stick and try again." });
        Emit(WritePhase.Verifying, $"Verifying {total} files on the stick…", 0, milestone: true);
        var failures = new List<string>();
        var n = 0;
        foreach (var (path, sha) in expected.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string? got = null;
            try { got = Hashing.Sha256(Fs.Join(root, path)); } catch { }
            if (got != sha) failures.Add($"{path}: expected {sha[..12]}…, got {(got != null ? got[..12] : "nothing")}");
            Emit(WritePhase.Verifying, $"Verified {path}", (double)++n / Math.Max(total, 1));
        }
        foreach (var (path, data) in generatedData.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            byte[]? back = null;
            try { back = File.ReadAllBytes(Fs.Join(root, path)); } catch { }
            if (back == null || !back.AsSpan().SequenceEqual(data)) failures.Add($"{path}: content differs");
        }
        if (failures.Count > 0) throw new StickError(StickErrorKind.Verify, failures);
        Emit(WritePhase.Verifying, $"All {total} files verified ✔", 1, milestone: true);

        // A template made on a Mac may carry Finder litter; clear it last, after every write.
        Emit(WritePhase.Finishing, "Cleaning up and ejecting…", milestone: true);
        CleanMacFiles(root);
        Volumes.Flush(root);

        var ejected = false;
        if (Eject)
        {
            ejected = Volumes.Eject(root);
            Emit(WritePhase.Finishing, ejected ? "Ejected. Safe to unplug." : "Could not eject: use Safely Remove Hardware before unplugging.", milestone: true);
        }
        return new WriteReport(disk, total, bytes, ejected);
    }

    internal static void RequireSameDevice(DiskInfo now, DiskInfo picked)
    {
        if (!now.IsSameDevice(picked))
            throw new StickError(StickErrorKind.Unsafe,
                $"Disk {now.Number} is now {now.DisplayName} ({now.SizeText}), not the {picked.DisplayName} ({picked.SizeText}) you picked. Was the stick swapped? Nothing was erased.");
    }

    /// <summary>Removes Finder/Spotlight litter that DOS and the UEFI menu would otherwise list.</summary>
    internal static void CleanMacFiles(string root)
    {
        foreach (var name in new[] { ".fseventsd", ".Spotlight-V100", ".Trashes", ".TemporaryItems" })
        {
            try { Directory.Delete(Path.Combine(root, name), recursive: true); } catch { }
        }
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
            {
                var n = Path.GetFileName(f);
                if (n.StartsWith("._") || n == ".DS_Store")
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
    }

    static readonly JsonSerializerOptions ManifestJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    sealed class Manifest
    {
        [JsonPropertyName("boards")] public List<string> Boards { get; set; } = new();
        [JsonPropertyName("created")] public string Created { get; set; } = "";
        [JsonPropertyName("files")] public List<ManifestFile> Files { get; set; } = new();
        [JsonPropertyName("mode")] public string Mode { get; set; } = "";
    }

    sealed class ManifestFile
    {
        [JsonPropertyName("path")] public string Path { get; set; } = "";
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    }
}
