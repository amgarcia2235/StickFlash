import AppKit
import SwiftUI

// MARK: - App icon

struct AppIconView: View {
    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 228, style: .continuous)
                .fill(LinearGradient(colors: [Color(red: 0.20, green: 0.42, blue: 0.95), Color(red: 0.36, green: 0.20, blue: 0.80)],
                                     startPoint: .topLeading, endPoint: .bottomTrailing))
                .padding(100)
                .shadow(color: .black.opacity(0.25), radius: 20, y: 12)
            Image(systemName: "memorychip")
                .font(.system(size: 420, weight: .regular))
                .foregroundStyle(.white.opacity(0.95))
                .offset(y: -10)
            Image(systemName: "bolt.fill")
                .font(.system(size: 210, weight: .bold))
                .foregroundStyle(Color(red: 1.0, green: 0.82, blue: 0.25))
                .shadow(color: .black.opacity(0.3), radius: 8, y: 4)
                .offset(x: 230, y: 230)
        }
        .frame(width: 1024, height: 1024)
    }

    @MainActor static func image(size: CGFloat = 1024) -> NSImage? {
        let renderer = ImageRenderer(content: AppIconView().scaleEffect(size / 1024).frame(width: size, height: size))
        renderer.scale = 1
        return renderer.nsImage
    }

    /// `StickFlash --export-iconset DIR` writes the PNGs iconutil needs (used by Scripts/make-app.sh).
    @MainActor static func exportIconset(to dir: URL) throws {
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        for base in [16, 32, 128, 256, 512] {
            for scale in [1, 2] {
                let px = CGFloat(base * scale)
                guard let img = image(size: px), let tiff = img.tiffRepresentation,
                      let png = NSBitmapImageRep(data: tiff)?.representation(using: .png, properties: [:]) else { continue }
                let name = scale == 1 ? "icon_\(base)x\(base).png" : "icon_\(base)x\(base)@2x.png"
                try png.write(to: dir.appendingPathComponent(name))
            }
        }
    }
}
