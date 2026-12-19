using System.Text.Json;
using System.Text.Json.Serialization;

namespace StickFlash.Core;

/// <summary>Board maker. Raw values are the folder names used in the firmware library.</summary>
[JsonConverter(typeof(VendorJson))]
public enum Vendor { Supermicro, AsrockRack, Asrock, Gigabyte, Msi, Unknown }

/// <summary>How the stick has to boot for this flash.</summary>
[JsonConverter(typeof(BootModeJson))]
public enum BootMode { Legacy, Uefi, FilesOnly }

/// <summary>A known way to flash a board family. See STICKFLASH-DESIGN.md section 4.</summary>
[JsonConverter(typeof(RecipeJson))]
public enum Recipe { SupermicroAfudos, SupermicroUefi, AsrockrackInstant, AsrockrackAfuefi, AsrockInstant, GigabyteUefi, MsiAfuefi, Unknown }

[JsonConverter(typeof(ReleaseStatusJson))]
public enum ReleaseStatus { Release, Beta, Final }

public static class EnumText
{
    public static readonly Vendor[] AllVendors = Enum.GetValues<Vendor>();

    public static string Raw(this Vendor v) => v switch
    {
        Vendor.Supermicro => "Supermicro",
        Vendor.AsrockRack => "ASRock Rack",
        Vendor.Asrock => "ASRock",
        Vendor.Gigabyte => "Gigabyte",
        Vendor.Msi => "MSI",
        _ => "Unknown",
    };

    public static Vendor VendorFromFolder(string folderName) =>
        AllVendors.FirstOrDefault(v => string.Equals(v.Raw(), folderName, StringComparison.OrdinalIgnoreCase), Vendor.Unknown);

    /// <summary>Key that opens the one-time boot menu during POST.</summary>
    public static string DefaultBootKey(this Vendor v) => v == Vendor.Gigabyte ? "F12" : "F11";
    public static string DefaultSetupKey(this Vendor v) => "DEL";

    public static string Raw(this BootMode b) => b switch
    {
        BootMode.Legacy => "legacy",
        BootMode.Uefi => "uefi",
        _ => "files-only",
    };

    public static string DisplayName(this BootMode b) => b switch
    {
        BootMode.Legacy => "Legacy (FreeDOS)",
        BootMode.Uefi => "UEFI shell",
        _ => "Files only",
    };

    public static string Raw(this Recipe r) => r switch
    {
        Recipe.SupermicroAfudos => "supermicro-afudos",
        Recipe.SupermicroUefi => "supermicro-uefi",
        Recipe.AsrockrackInstant => "asrockrack-instant",
        Recipe.AsrockrackAfuefi => "asrockrack-afuefi",
        Recipe.AsrockInstant => "asrock-instant",
        Recipe.GigabyteUefi => "gigabyte-uefi",
        Recipe.MsiAfuefi => "msi-afuefi",
        _ => "unknown",
    };

    public static BootMode Boot(this Recipe r) => r switch
    {
        Recipe.SupermicroAfudos => BootMode.Legacy,
        Recipe.AsrockrackInstant or Recipe.AsrockInstant => BootMode.FilesOnly,
        _ => BootMode.Uefi,
    };

    public static string DisplayName(this Recipe r) => r switch
    {
        Recipe.SupermicroAfudos => "Supermicro AFUDOS (FreeDOS)",
        Recipe.SupermicroUefi => "Supermicro UEFI flash.nsh",
        Recipe.AsrockrackInstant => "ASRock Rack Instant Flash",
        Recipe.AsrockrackAfuefi => "ASRock AFUEFI (UEFI shell)",
        Recipe.AsrockInstant => "ASRock Instant Flash",
        Recipe.GigabyteUefi => "Gigabyte UEFI script",
        Recipe.MsiAfuefi => "MSI AFUEFI",
        _ => "Unknown, set by hand",
    };

    /// <summary>Lower is easier for the person at the server: Instant Flash &lt; UEFI script &lt; DOS.</summary>
    public static int EasiestRank(this Recipe r) => r.Boot() switch
    {
        BootMode.FilesOnly => 0,
        BootMode.Uefi => 1,
        _ => 2,
    };

    public static string Raw(this ReleaseStatus s) => s switch
    {
        ReleaseStatus.Beta => "beta",
        ReleaseStatus.Final => "final",
        _ => "release",
    };
}

// MARK: - JSON for the enums: the same raw strings the Mac app writes.

public abstract class RawEnumJson<T> : JsonConverter<T> where T : struct, Enum
{
    protected abstract string ToRaw(T value);

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var s = reader.GetString();
        foreach (var v in Enum.GetValues<T>())
            if (ToRaw(v) == s) return v;
        throw new JsonException($"\"{s}\" is not a valid {typeof(T).Name}.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(ToRaw(value));
}

public sealed class VendorJson : RawEnumJson<Vendor> { protected override string ToRaw(Vendor v) => v.Raw(); }
public sealed class BootModeJson : RawEnumJson<BootMode> { protected override string ToRaw(BootMode v) => v.Raw(); }
public sealed class RecipeJson : RawEnumJson<Recipe> { protected override string ToRaw(Recipe v) => v.Raw(); }
public sealed class ReleaseStatusJson : RawEnumJson<ReleaseStatus> { protected override string ToRaw(ReleaseStatus v) => v.Raw(); }

// MARK: - Catalog (stickflash.json). Properties are declared in key order so the file matches the Mac app's sorted keys.

public sealed class BiosEntry
{
    [JsonPropertyName("boot"), JsonRequired] public BootMode Boot { get; set; }
    /// <summary>The full command the stick runs, for reference and auto-flash.</summary>
    [JsonPropertyName("command")] public string? Command { get; set; }
    [JsonPropertyName("date")] public string? Date { get; set; }
    /// <summary>Extra images the recipe needs (e.g. Gigabyte flash_G.rom), relative to Path.</summary>
    [JsonPropertyName("extra_images")] public List<string>? ExtraImages { get; set; }
    /// <summary>Image file, relative to Path.</summary>
    [JsonPropertyName("image"), JsonRequired] public string Image { get; set; } = "";
    [JsonPropertyName("notes")] public string? Notes { get; set; }
    /// <summary>Folder (relative to the board folder, forward slashes) that gets copied to the stick.</summary>
    [JsonPropertyName("path"), JsonRequired] public string Path { get; set; } = ".";
    [JsonPropertyName("recipe"), JsonRequired] public Recipe Recipe { get; set; }
    /// <summary>Vendor script to run, relative to Path (FLASH.BAT, ami.bat, flash.nsh, f.nsh).</summary>
    [JsonPropertyName("script")] public string? Script { get; set; }
    /// <summary>The one file check there is: no image, nothing to put on a stick. Hashes aren't compared with anything.</summary>
    public bool ImageMissing(string boardFolder) => !File.Exists(Fs.Join(Fs.Join(boardFolder, Path), Image));

    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    /// <summary>Where the trusted hash came from. "self" means it was only recorded by StickFlash.</summary>
    [JsonPropertyName("sha256_source")] public string? Sha256Source { get; set; }
    [JsonPropertyName("status"), JsonRequired] public ReleaseStatus Status { get; set; } = ReleaseStatus.Release;
    /// <summary>Vendor 16-bit checksum (e.g. MSI checksum.txt), hex.</summary>
    [JsonPropertyName("vendor_checksum16")] public string? VendorChecksum16 { get; set; }
    [JsonPropertyName("vendor_url")] public string? VendorUrl { get; set; }
    [JsonPropertyName("version"), JsonRequired] public string Version { get; set; } = "";
}

public sealed class BmcEntry
{
    [JsonPropertyName("method"), JsonRequired] public string Method { get; set; } = "bmc-web";
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("version"), JsonRequired] public string Version { get; set; } = "";
}

public sealed class BoardCatalog
{
    public const int CurrentSchema = 1;
    public const string FileName = "stickflash.json";

    [JsonPropertyName("aliases"), JsonRequired] public List<string> Aliases { get; set; } = new();
    [JsonPropertyName("bios"), JsonRequired] public List<BiosEntry> Bios { get; set; } = new();
    [JsonPropertyName("bmc"), JsonRequired] public List<BmcEntry> Bmc { get; set; } = new();
    [JsonPropertyName("board"), JsonRequired] public string Board { get; set; } = "";
    [JsonPropertyName("boot_key"), JsonRequired] public string BootKey { get; set; } = "F11";
    [JsonPropertyName("post_flash"), JsonRequired] public List<string> PostFlash { get; set; } = new();
    [JsonPropertyName("recovery")] public string? Recovery { get; set; }
    [JsonPropertyName("revision")] public string? Revision { get; set; }
    [JsonPropertyName("schema"), JsonRequired] public int Schema { get; set; } = CurrentSchema;
    [JsonPropertyName("setup_key"), JsonRequired] public string SetupKey { get; set; } = "DEL";
    [JsonPropertyName("smbios_match"), JsonRequired] public List<string> SmbiosMatch { get; set; } = new();
    [JsonPropertyName("vendor"), JsonRequired] public Vendor Vendor { get; set; } = Vendor.Unknown;

    [JsonIgnore] public string DisplayName => Revision is { } r ? $"{Board} rev {r}" : Board;

    public static List<string> DefaultPostFlash(Vendor vendor) => new()
    {
        "AC power-cycle: pull both power cords for 30 seconds, then plug back in",
        $"Enter setup ({vendor.DefaultSetupKey()}) and load optimized defaults, then save",
        "Check the BIOS version on the setup main page",
        "Set date and time",
    };

    /// <summary>Deep copy, for editing a draft.</summary>
    public BoardCatalog Clone() => CatalogStore.Decode(CatalogStore.Encode(this));

    /// <summary>Value equality, the way the Mac app compares catalog structs.</summary>
    public bool SameAs(BoardCatalog other) => CatalogStore.Encode(this).AsSpan().SequenceEqual(CatalogStore.Encode(other));
}
