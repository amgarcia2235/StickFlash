import AppKit
import SwiftUI
import StickFlashCore

extension Color {
    /// Anti-static mat blue, and the yellow of anti-static warning labels for the one thing to press next.
    static let mat = Color(red: 0.09, green: 0.25, blue: 0.36)
    static let matDeep = Color(red: 0.05, green: 0.15, blue: 0.22)
    static let esd = Color(red: 1.0, green: 0.80, blue: 0.20)
    static let alarm = Color(red: 1.0, green: 0.48, blue: 0.42)
    static let dim = Color.white.opacity(0.74)
}

extension Font {
    /// Board names, as they're printed on the board itself.
    static func board(_ size: CGFloat, _ weight: Font.Weight = .semibold) -> Font { .system(size: size, weight: weight, design: .monospaced) }
}

extension BootMode {
    var shortName: String { self == .legacy ? "Legacy" : "UEFI" }
    /// Which boot menu entry to pick for the stick.
    var bootEntry: String { self == .legacy ? "the entry without “UEFI” in its name" : "the entry that starts with “UEFI:” (Secure Boot off)" }
}

extension StickMode {
    var blurb: String {
        switch self {
        case .menu: return "Pick the board and the steps at the server."
        case .single: return "The menu, plus the BIOS file for Instant Flash."
        case .auto: return "One key press backs up, then flashes."
        case .iso: return "A file for the remote console. No backup is saved."
        }
    }
}

struct KeyCap: View {
    var key: String
    var body: some View {
        Text(key).font(.callout.weight(.semibold).monospaced())
            .padding(.horizontal, 6).padding(.vertical, 1)
            .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(Color.secondary.opacity(0.5)))
    }
}

struct CopyButton: View {
    var text: String
    var title = "Copy"
    var showsTitle = false
    @State private var copied = false

    var body: some View {
        Button {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text, forType: .string)
            copied = true
            Task { try? await Task.sleep(for: .seconds(1.5)); copied = false }
        } label: {
            if showsTitle { Label(copied ? "Copied" : title, systemImage: copied ? "checkmark" : "doc.on.doc") }
            else { Image(systemName: copied ? "checkmark" : "doc.on.doc") }
        }
        .help(title)
        .accessibilityLabel(copied ? "Copied" : title)
    }
}

/// Yellow for the next step, quiet for everything else. Disabled buttons lose their fill.
struct BenchButton: ButtonStyle {
    var main = false
    @Environment(\.isEnabled) private var enabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 14, weight: .semibold)).lineLimit(1)
            .foregroundStyle(!enabled ? Color.white.opacity(0.42) : main ? Color.black : Color.white)
            .padding(.horizontal, 16).frame(height: 36)
            .background(RoundedRectangle(cornerRadius: 7).fill(!enabled ? Color.white.opacity(0.06) : main ? Color.esd : Color.white.opacity(0.16)))
            .opacity(configuration.isPressed ? 0.7 : 1)
            .contentShape(Rectangle())
    }
}

/// One line of a board's spec sheet: label on the left, value on the right, a hairline above.
struct SpecRow<Content: View>: View {
    var label: String
    @ViewBuilder var content: Content

    var body: some View {
        VStack(spacing: 0) {
            Divider()
            HStack(alignment: .firstTextBaseline, spacing: 16) {
                Text(label).foregroundStyle(.secondary).frame(width: 104, alignment: .leading)
                VStack(alignment: .leading, spacing: 6) { content }
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(.vertical, 12)
        }
    }
}

struct StepList: View {
    var steps: [String]
    var large = false
    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            ForEach(Array(steps.enumerated()), id: \.offset) { i, s in
                HStack(alignment: .firstTextBaseline, spacing: 10) {
                    Text("\(i + 1)").font(large ? .title2.weight(.bold) : .callout.weight(.semibold)).monospacedDigit().foregroundStyle(Color.esd)
                        .frame(width: large ? 28 : 18, alignment: .trailing)
                    Text(s).font(large ? .title3 : .body).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .textSelection(.enabled)
    }
}
