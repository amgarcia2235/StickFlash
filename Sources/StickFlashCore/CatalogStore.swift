import Foundation

/// Reads and writes `stickflash.json` in a board folder.
public enum CatalogStore {
    public static func load(from url: URL) throws -> BoardCatalog {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(BoardCatalog.self, from: Data(contentsOf: url))
    }

    public static func encode(_ catalog: BoardCatalog) throws -> Data {
        let encoder = JSONEncoder()
        encoder.keyEncodingStrategy = .convertToSnakeCase
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        return try encoder.encode(catalog)
    }

    /// Writes atomically next to the firmware. This is the only place StickFlash writes into the library.
    public static func save(_ catalog: BoardCatalog, inBoardFolder folder: URL) throws {
        let url = folder.appendingPathComponent(BoardCatalog.fileName)
        try encode(catalog).write(to: url, options: .atomic)
    }
}
