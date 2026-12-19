import CryptoKit
import Foundation

public enum Hashing {
    /// Streams the file so large images don't load into memory at once.
    /// `uncached` asks macOS not to keep what it reads (used when reading a stick back).
    public static func sha256(of url: URL, uncached: Bool = false) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        if uncached { _ = fcntl(handle.fileDescriptor, F_NOCACHE, 1) }
        var hasher = SHA256()
        while let chunk = try handle.read(upToCount: 4 << 20), !chunk.isEmpty {
            hasher.update(data: chunk)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }
}
