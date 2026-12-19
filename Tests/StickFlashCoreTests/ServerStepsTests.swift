import Testing
@testable import StickFlashCore

@Suite struct ServerStepsTests {
    @Test func splitsStepsFromNotes() {
        let r = ServerSteps.parse("Title\nBoard  BIOS 3.6\n\n1. Plug in.\n2. Press F11.\n   Legacy: no UEFI.\n3. Flash.\n\nOnly flashes once.")
        #expect(r.steps == ["Plug in.", "Press F11. Legacy: no UEFI.", "Flash."])
        #expect(r.notes == ["Only flashes once."])
    }
}
