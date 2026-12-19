import CoreGraphics
import Foundation

/// Where things sit on a motherboard, read by eye from the maker's own top-down photo (December 2026).
/// Positions are percent of the photo's width and height, good to about 1%. Nothing here affects flashing.
public struct BoardLayout: Sendable, Equatable {
    public enum Kind: Character, Sendable {
        case socket = "S", plasticSocket = "A", memory = "D", flatMemory = "H", slot = "P", port = "I"
        case heatsink = "F", connector = "C", battery = "B", cutout = "N"
    }
    public struct Part: Sendable, Equatable {
        public var kind: Kind
        /// 0 to 1 across and down.
        public var rect: CGRect
        /// One letter per memory slot, otherwise one: k black, b blue, w white, s silver, t teal, c cyan, o orange, r red.
        public var colors: String
    }
    /// g green, k black, u blue.
    public var mask: Character
    /// Width over height.
    public var ratio: Double
    public var parts: [Part]

    public var memorySlots: Int { parts.filter { $0.kind == .memory || $0.kind == .flatMemory }.reduce(0) { $0 + $1.colors.count } }
    public var sockets: Int { parts.filter { $0.kind == .socket || $0.kind == .plasticSocket }.count }

    /// "g 0.97 ; S 45 46 67 75 ; D 77 32 92 90 kbkb": mask and ratio, then kind, left, top, right, bottom, colors.
    init?(_ text: String) {
        let items = text.split(separator: ";").map { $0.split(whereSeparator: \.isWhitespace).map(String.init) }
        guard let head = items.first, head.count == 2, let m = head[0].first, let r = Double(head[1]) else { return nil }
        mask = m; ratio = r; parts = []
        for f in items.dropFirst() where !f.isEmpty {
            guard let k = f[0].first.flatMap(Kind.init(rawValue:)), f.count >= 5,
                  let x = Double(f[1]), let y = Double(f[2]), let x2 = Double(f[3]), let y2 = Double(f[4]), x2 > x, y2 > y else { return nil }
            parts.append(Part(kind: k, rect: CGRect(x: x / 100, y: y / 100, width: (x2 - x) / 100, height: (y2 - y) / 100),
                              colors: f.count > 5 ? f[5] : "s"))
        }
    }

    /// nil for a board nobody has measured yet; the app then draws a blank board.
    public static func of(_ board: String) -> BoardLayout? {
        let name = board.components(separatedBy: " + ")[0].components(separatedBy: " rev ")[0].trimmingCharacters(in: .whitespaces).uppercased()
        return all[name]
    }

    public static let all: [String: BoardLayout] = text.compactMapValues(BoardLayout.init)

    static let text: [String: String] = [
        "H13SAE-MF": """
            k 0.97; I 37 0 44 12 w; I 46 0 53 12 w; I 56 0 63 12 w; I 65 0 73 9; I 76 0 86 12 t; I 90 0 99 9;
            P 6.5 20 9.5 55 s; P 23 20 27 57 s; P 33.5 20 35 35 k; F 39 30 70 36 k; C 39 36.5 72 40 o; S 45 51 69 80;
            D 77 36 92 88 kkkk; F 8 71 24 85 k; C 1 92 16 99 k; C 17 92 26 99 c
            """,
        "X10DRL-I": """
            g 1.18; I 52 0 62 3 b; I 63.5 1 69 10; I 70 1 75 10; I 76.5 0 80.5 9; I 82 0 89 9; I 90 0 99 3 k;
            P 5 19 8 40 k; P 13 19 16 40 k; P 20 19 22.5 40 k; P 25.5 19 28 40 k; P 32 19 35 53 k; P 39 19 41 37 k;
            D 41.5 8 47 63 bb; D 35 45 40.5 99 bb; D 92.5 8 98.5 63 bb; D 86 46 92 99 bb; S 57 22 84 55; S 48 58 77 92;
            F 60 11 82 17; F 10 71 26 87; B 21.5 55.5 27.5 63; C 1 69 5.5 94 w; C 6.5 72 9 79 o; C 6.5 87 9 93 o; C 96.5 69 99.5 89 w
            """,
        "X10DRI-T": """
            g 0.91; I 52 0 62 2.5 b; I 63 1 69 9; I 70 1 75 9; I 76 1 80 7; I 82 0 88 9; I 89 0 98 3 k; F 28 5 44 13;
            P 5 14 8 30 k; P 12 14 15 46 k; P 18 14 20.5 30 k; P 25 14 28 46 k; P 31.5 14 34 30 k; P 38.5 14 41 46 k;
            D 48 6 60 48 kbkb; D 89 8 100 50 kbkb; D 33.5 60 46 100 bkbk; D 79 55 91 99 bkbk; S 62 20 87 49; S 48 61 72 90;
            F 10 74 24 87; B 17 66 23.5 72; C 1 82 7 92 w; C 9 95 25 99 w; C 97 81 99.8 98 w
            """,
        "X10SLD-F": """
            g 0.29; N 0 0 25 9; N 0 82 75 100; I 50 1 61 7; I 68 0 92 3 w; P 7 10 12 22 k; P 91 12 97 26 k;
            D 0.5 39 30 75 bkbk; S 44 48 87 66; F 50 30 75 38; B 22 28 39 33; C 93 28 99 33 c; C 89 70 99 74 b; C 85 84 99 88 b
            """,
        "X10SLL-F": """
            g 0.97; I 40.5 0 53 4 b; I 55 2 61 10; I 62.5 2 69 10; I 71 2 76 11; I 78 1 85.5 12; I 88 0 99 4 k;
            P 6.5 20 9.5 43 k; P 14.5 20 18 43 k; P 23 20 26.5 60 k; F 32.5 27 54.5 30.5; S 46 40 67 69;
            D 76 27 83 86 kb; D 85 27 92 86 kb; F 14 72 28 84 k; B 11.5 52 20.5 60.5;
            C 3.5 90 10 99 k; C 11 90 17.5 93.5 w; C 11 94 17.5 99 k; C 96 72 99.7 93 w; C 95 20 99.5 24 w
            """,
        "X10SLM-F": """
            g 0.98; I 40.5 0 53 4 b; I 55 2 61 10; I 62.5 2 69 10; I 71 2 76 11; I 78 1 85.5 12; I 88 0 99 4 k;
            P 6.5 20 9.5 43 k; P 14.5 20 18 43 k; P 23 20 26.5 60 k; F 32.5 27 54.5 30.5; S 46 40 67 69;
            D 76 27 83 86 kb; D 85 27 92 86 kb; F 14 72 28 84 k; B 11.5 52 20.5 60.5;
            C 3.5 90 10 93.5 w; C 3.5 94 10 99 k; C 11 90 17.5 99 w; C 96 72 99.7 93 w; C 95 20 99.5 24 w
            """,
        "X10SRL-F": """
            g 1.22; I 52 0 62 3 b; I 63.5 1 69 12; I 70 1 75 12; I 76.5 1 80.5 9; I 82 1 88 11; I 90 0 99 3 k;
            P 5.5 19 8 42 k; P 11.5 19 14 42 k; P 18 19 20.5 42 k; P 25 19 27.5 58 k; P 31.5 19 34 43 k; P 38 19 41 56 k; P 45 19 47.5 43 k;
            D 48 20 60 78 bkbk; D 89 18 100 76 bkbk; F 63 25 86 28.5; S 62 35 86 75; F 14 71 30 90; B 29 42.5 35.5 51;
            C 1 84 5 99 w; C 10 92 20 99 w; C 7 75 9.5 82 o; C 7 90 9.5 97 o; C 41.5 90 44.5 99 c; C 90.5 80 94 99 w
            """,
        "X10SRI-F": """
            g 1.22; I 52 0 62 3 b; I 63.5 1 69 12; I 70 1 75 12; I 76.5 1 80.5 9; I 82 1 88 11; I 90 0 99 3 k;
            P 5 19 7.5 42 k; P 12 19 14.5 42 k; P 18 19 20.5 56 k; P 25 19 27.5 43 k; P 32 19 34.5 43 k; P 38.5 19 41 56 k;
            D 48.5 20 60 78 bkbk; D 89 18 100 76 kbbk; F 63 25 86 28.5; S 62 35 86 75; F 14 71 30 90; B 29 42.5 35.5 51;
            C 1 84 5 99 w; C 10 92 20 99 w; C 7 75 9.5 82 o; C 7 90 9.5 97 o; C 41.5 90 44.5 99 c; C 90.5 80 94 99 w
            """,
        "X11DPL-I": """
            g 1.19; I 50 0 55.5 9; I 57 1 62 10 w; F 63 1 83 5; I 88 0 97 1.5 b;
            P 5 17 8 40 k; P 12 17 15 40 k; P 18.5 17 21 52 k; P 25 17 28 40 k; P 31.5 17 34 52 k; P 38.5 17 41 40 k;
            D 41.5 6 47.5 61 bb; D 34.5 44 40 99 bb; D 93.5 6 99 61 bb; D 86.5 44 92.5 99 bb; S 56 11 85 47; S 49 57 78 90;
            F 10 78 28 92; B 23 40 29 48; C 1 67 5.5 92 w; C 6.5 70 9 76 o; C 6.5 85 9 92 o; C 96.5 66 99.5 87 w; F 50 96.5 76 99.5
            """,
        "X11DPI-NT": """
            g 0.91; I 52 0 62 3 b; I 63 1 75 9; I 76 1 81 6; I 82 0 89 9; I 90 0 98 2 k;
            P 5 14 8 32 k; P 12 14 14.5 45 k; P 18.5 14 21 32 k; P 25 14 28 46 k; P 32 14 34.5 46 k; P 38.5 14 41 46 k;
            D 49 6 60 49 bbbk; D 90 8 100 50 bbbk; D 34 59 46 100 bbbk; D 76 59 88 100 kbbb; F 62 9 83 14; S 62 19 87 51; S 48 60 73 91;
            F 7 75 27 90; B 17 35 24.5 42; C 0.5 75 3 92 k; C 7 93 12 98 o; C 96.5 82 99.7 97 w; C 96.5 67 99.7 73 w; C 96.5 74 99.7 80 w
            """,
        "X11SSL-F": """
            g 0.97; I 40 0 52 4 b; I 54 2 60.5 10; I 62 2 69 10; I 70 1 75.5 8; I 76 1 84 12; I 85 0 98 3 k;
            P 14 20 18 42 k; P 23 20 27 60 k; P 31 20 34.5 42 k; F 39 33 67 37; S 45 46 67 75; D 77 32 92 90 kbkb;
            F 9 66 28.5 82; B 12.5 52.5 21.5 61; C 1 88 8 99 w; C 11 91 17 97 o; C 27 91 30 99 c; C 95.5 76 99.7 97 w
            """,
        "X9DRI-F": """
            g 0.94; I 51 0 62 2 b; I 64 0 68 6; I 69 0 73 6; I 76 0 79 4; I 82 0 87 6 w; I 88 0 97 2 k;
            P 6 13 8 29 k; P 10 13 12 29 k; P 15 13 17.5 40 k; P 25 13 27.5 40 k; P 31 13 33 29 k; P 38 13 40.5 40 k;
            D 48 1 60 47 bkbk; D 87 8 100 53 kbkb; D 37 56 50 100 bkbk; D 78 56 90 100 bkbk; F 64 11 86 14; S 63 18 84 49; S 53 59 75 90;
            F 8 64 29 84; B 30 49 36.5 55; C 0.5 73 5 83 k; C 96 74 99.7 96 w
            """,
        "X9SCM-F": """
            g 1.0; I 42 0 48.5 8; I 49.5 0 56 8; I 58 0 70 2.5 b; I 75 0 86 4 t; I 87 0 93 9; I 94 0 99.5 6 w;
            P 7 17 10 40 k; P 15 17 18.5 40 k; P 22 17 25.5 40 k; P 29 17 32.5 40 k; F 38 33 64 37; S 46 47 66 75;
            D 76 30 83 91 kb; D 85 30 92 91 kb; F 15 66 28 79; B 12 43 20.5 51; C 3 79 10 91 k; C 10.5 85 17 91 w; C 96 25 99.7 47 w; C 96 16 99.7 23 w
            """,
        "X9SRI-F": """
            g 1.25; I 53 0 59 9; I 60 0 65 9; I 66 0 76 3 b; I 78 0 88 3 k; I 89 0 94 10; I 95 0 99.5 7 w;
            P 25 17 28 55 k; P 32 17 35 49 k; P 39 17 42 49 k; D 43 14 55 75 bkbk; D 87 15 99 77 kbkb; F 60 20 83 24; S 56 31 84 67;
            F 26 73 39 91; B 27 64 33.5 72; C 8 94 34 99.5 k; C 0.5 81 5 94 k; C 88 79 92 99 w
            """,
        "B650D4U-2L2T-BCM": """
            g 0.98; I 42 0 50 16; I 51 0 59 10 w; I 60 0 67 6; I 69 0 76 10 w; I 77 0 85 10 w; I 87 0 98 9 t; F 40 19 55 34;
            P 7 19 10 28 k; P 23 19 28 60 k; P 31 19 35.5 35 k; C 44 41 69 44 k; C 44 77 69 81 k; S 45 44 70 77; D 79 33 93 88 kbkb;
            F 14 71 29 84; F 41 90 75 93.5; C 11 90 17 95 w; C 19 90 26 95 w; C 0.5 72 3 80 c; C 95 73 99 94 k
            """,
        "E3C242D4U2-2T": """
            g 0.99; I 39 0 44 7; I 48 0 53 7; I 55 0 62.5 12; I 63 0 70.5 12; I 77 0 83 9; I 86 0 94 8 t; F 42 16 63 31; F 46 36 73 43;
            P 6 18 10 42 b; P 23 18 27 56 b; P 31.5 18 34.5 28 b; S 49 50 67 78; D 79.5 33 93 92 wbwb; F 13 72 27 85; B 55.5 90 64.5 98.5;
            C 1.5 85 8 99 w; C 51 92 54 99 r; C 41.5 89 44.5 97 c; C 95 73 99.5 95 k
            """,
        "TRX40D8-2N2T": """
            g 1.23; I 50 0 55 10 k; I 56.5 0 62 10 k; I 64 0 70 11 w; I 71 0 78 11 w; I 79.5 0 84.5 9 w; I 86 0 95 3 b; F 15 2 49 17;
            P 5 17 7.5 42 k; P 18.5 17 21 56 k; P 32 17 34.5 56 k; P 45 17 48 56 k; D 50 18 60 77 bwbw; D 89.5 18 99.5 77 wbwb; S 61.5 23 87 70;
            F 29 83 45 97; F 58 85 87 99 k; B 17.5 62.5 24.5 71; C 5 72 7 79 r; C 5 88 7 95 r; C 92 78 96 99 k
            """,
        "X470D4U2-2T": """
            g 0.98; I 45.5 0 52 17; I 54.5 0 62 13; I 82 0 93 10 t; F 27 18 45 34; F 50 22 70 26.5; F 37 37 44.5 64;
            P 6.5 18 10 58 b; P 14 18 18 28 b; P 23 18 27 58 b; C 50 32 76 38 k; C 50 67 76 73 k; A 52 43 75 63; D 81 20 94 79 wbwb;
            F 13 70 26 82; B 12.5 60 21.5 68.5; C 17 87 23.5 93 w; C 24.5 87 31 93 w; C 36 91 39 99 r; C 96 73 99.5 93 k
            """,
        "X570D4U": """
            g 0.99; I 62 0 64.5 8; I 67 0 75 11 w; I 77 0 84 11 w; I 88 0 99 9 t; P 6.5 18 9.5 41 k; P 14 18 18 28 k; P 23 18 27 55 k;
            F 27.5 31 35 66; F 47 21 67 25; C 46 32 73 38 k; C 46 68 73 74 k; A 49.5 44 72 63; D 80.5 23 94 83 wbwb; F 7.5 72 28.5 85;
            C 5 88 12 95 w; C 24 88 31 95 w; C 36 90 39.5 99 c; C 41 91 45 99 r; C 95.5 74 99.5 95 k
            """,
        "X570D4U-2L2T": """
            g 0.98; I 53.5 0 61 16; I 63 0 65.5 9; I 68 0 75.5 11 w; I 77.5 0 84.5 11 w; I 88 0 99 10 t; F 28 10 46.5 26; F 47.5 22 67 26;
            P 6.5 19 9.5 42 k; P 14 19 18 29 k; P 23 19 27 55 k; F 28 32 35 66; C 46 33 73 39 k; C 46 68 73 74 k; A 50 44 71 64;
            D 81 22 95 82 wbwb; F 8 72 28.5 84; C 5 88 12 94 w; C 24 88 31 94 w; C 37 89 40 98 c; C 42 91 45 98 r; C 95.5 73 99.5 95 k
            """,
        "Z690D4ID-2T-G5-X550": """
            g 0.79; I 8 1 19 13 w; I 22 1 25 12; I 29 0 47 4 b; I 62 0 72 19; P 1 22 6.5 75 k; F 8 30 15 69; F 80 7 94 19;
            C 35 13 49 24 k; S 30 31 59 67; D 73 22 91 89 bkbk; F 45 73 66 87; C 9 74 13 85 c; C 94 83 99.5 93 k
            """,
        "WRX90 WS EVO": """
            k 0.92; F 9 1 48 12 k; I 52 0 56 6 w; I 57 0 63 12; I 64 0 70 8; I 72 0 76 6; I 79 0 83 6; I 84 0 89 6; F 61 9 94 21 k;
            P 5 13 8 40 s; P 11.5 13 14.5 40 s; P 18.5 13 21.5 40 s; P 25 13 28 40 s; P 31.5 13 35 40 s; P 38.5 13 41.5 40 s; P 45.5 13 48.5 40 s;
            S 62 30 87 65; D 50 27 59 70 kkkk; D 90 27 99.5 70 kkkk; F 8 68 40 87 k; F 50 73 95 87 k; F 4 88 86 95 k; C 95.5 12 99 21 k
            """,
        "MC13-LE3": """
            u 0.96; I 37 2 44.5 14 w; I 46 0 59 13 t; I 61 3 67.5 14 w; I 71 1 82.5 20; P 6.5 21 10 36 k; P 23 21 26.5 56 s; F 34 31 62 36;
            F 69.5 24 82 36; C 45 45 71 50 k; C 45 80 71 85 k; S 47 51 69 79; D 80 35 93 92 kbkb; F 12.5 74 25 87; C 10 91 23 97 k; C 96.5 73 99.7 93 k
            """,
        "MZ33-AR1": """
            u 1.13; I 0 4 10 14 t; I 3 16 11.5 22 w; I 3 24 11.5 30 w; I 1.5 30.5 9.5 37 w; H 54 1 96 31 bkbkbkbkbkbk; H 54 66 96 96 kbkbkbkbkbkb;
            S 56 33 90 64; P 16 52 42 55 s; P 16 58.5 42 61.5 s; P 16 72 42 75 s; P 16 79 42 82 s; F 22 18 30 28; F 44 25 47 52; F 95 35 98 62; F 46 71 49 87;
            B 10.5 44 16.5 51; C 22 0.5 41 3 k; C 16 0.5 19.5 3.5 k; C 40.5 0.5 44.5 3.5 k; C 45.5 0.5 50 3.5 k;
            C 97.5 4 99.7 12 k; C 97.5 14 99.7 22 k; C 97.5 24 99.7 32 k; C 97.5 76 99.7 84 k; C 97.5 86 99.7 94 k
            """,
        "D3051GB2N-10G": """
            g 0.95; I 38 2 46 14; I 47 2 55 14; I 65 1 74 13; I 75 1 80 10; I 82 0 96 11 t; F 14 9 31 16; P 15 20 19 43 k; P 31 20 36 56 k;
            F 38 26 78 31; S 47 44 72 73; D 81 29 95 87 kbkb; F 16 73 29 87; B 70.5 83 78.5 91; C 37 91 40 98 r; C 41 93 51 99 w; C 0.5 90 3 99 b;
            C 68 96 90 99 w; C 96 75 99.7 95 k
            """,
    ]
}
