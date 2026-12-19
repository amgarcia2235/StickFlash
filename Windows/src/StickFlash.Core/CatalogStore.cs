using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StickFlash.Core;

/// <summary>Reads and writes stickflash.json in a board folder. Same format as the Mac app.</summary>
public static class CatalogStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // no \/ escaping, like .withoutEscapingSlashes
    };

    public static BoardCatalog Load(string file) => Decode(File.ReadAllBytes(file));

    public static BoardCatalog Decode(byte[] data) =>
        JsonSerializer.Deserialize<BoardCatalog>(data, Options) ?? throw new JsonException("Empty catalog.");

    public static byte[] Encode(BoardCatalog catalog) => JsonSerializer.SerializeToUtf8Bytes(catalog, Options);

    /// <summary>Writes atomically next to the firmware. This is the only place StickFlash writes into the library.</summary>
    public static void Save(BoardCatalog catalog, string boardFolder)
    {
        var path = Path.Combine(boardFolder, BoardCatalog.FileName);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Encode(catalog));
        File.Move(tmp, path, overwrite: true);
    }
}
