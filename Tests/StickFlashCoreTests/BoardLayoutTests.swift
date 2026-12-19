import Testing
@testable import StickFlashCore

@Suite struct BoardLayoutTests {
    /// Sockets and memory slots from the makers' specifications; a misread photo shows up here.
    @Test(arguments: [("H13SAE-MF", 1, 4), ("X10DRL-i", 2, 8), ("X10DRi-T + X10DRi", 2, 16), ("X10SLD-F", 1, 4), ("X10SLL-F", 1, 4),
                      ("X10SLM-F", 1, 4), ("X10SRL-F", 1, 8), ("X10SRi-F", 1, 8), ("X11DPL-i", 2, 8), ("X11DPi-NT", 2, 16), ("X11SSL-F", 1, 4),
                      ("X9DRi-F", 2, 16), ("X9SCM-F", 1, 4), ("X9SRi-F", 1, 8), ("B650D4U-2L2T-BCM", 1, 4), ("E3C242D4U2-2T", 1, 4),
                      ("TRX40D8-2N2T", 1, 8), ("X470D4U2-2T", 1, 4), ("X570D4U", 1, 4), ("X570D4U-2L2T", 1, 4), ("Z690D4ID-2T-G5-X550", 1, 4),
                      ("WRX90 WS EVO", 1, 8), ("MC13-LE3", 1, 4), ("MZ33-AR1 rev 3.x", 1, 24), ("D3051GB2N-10G", 1, 4)])
    func matchesTheSpec(board: String, sockets: Int, memory: Int) throws {
        let l = try #require(BoardLayout.of(board))
        #expect(l.sockets == sockets)
        #expect(l.memorySlots == memory)
        #expect(l.parts.allSatisfy { $0.rect.minX >= 0 && $0.rect.minY >= 0 && $0.rect.maxX <= 1.001 && $0.rect.maxY <= 1.001 })
    }

    @Test func everyLayoutParses() {
        #expect(BoardLayout.all.count == BoardLayout.text.count)
        #expect(BoardLayout.of("X99 UNKNOWN") == nil)
    }
}
