import SwiftUI
import StickFlashCore

/// The bench: an anti-static mat with its printed grid.
struct Mat: View {
    var body: some View {
        Canvas { g, size in
            g.fill(Path(CGRect(origin: .zero, size: size)), with: .color(.mat))
            var fine = Path(), bold = Path()
            for (i, x) in stride(from: 0, through: size.width, by: 24).enumerated() {
                let line = Path { $0.move(to: .init(x: x, y: 0)); $0.addLine(to: .init(x: x, y: size.height)) }
                if i % 5 == 0 { bold.addPath(line) } else { fine.addPath(line) }
            }
            for (i, y) in stride(from: 0, through: size.height, by: 24).enumerated() {
                let line = Path { $0.move(to: .init(x: 0, y: y)); $0.addLine(to: .init(x: size.width, y: y)) }
                if i % 5 == 0 { bold.addPath(line) } else { fine.addPath(line) }
            }
            g.stroke(fine, with: .color(.white.opacity(0.035)), lineWidth: 1)
            g.stroke(bold, with: .color(.white.opacity(0.08)), lineWidth: 1)
        }
        .ignoresSafeArea()
        .accessibilityHidden(true)
    }
}

/// A motherboard drawn from its measured layout. Boards nobody has measured get a blank one.
struct BoardArt: View {
    var board: String
    /// Lays very long, narrow boards on their side so they fit a tile.
    var turnsNarrow = true

    private var layout: BoardLayout? { BoardLayout.of(board) }
    private var turned: Bool { turnsNarrow && (layout?.ratio ?? 1) < 0.5 }

    var body: some View {
        let l = layout, ratio = l?.ratio ?? 1
        Canvas { g, s in
            if turned {
                g.translateBy(x: 0, y: s.height); g.rotate(by: .degrees(-90))
                draw(l, &g, CGSize(width: s.height, height: s.width))
            } else { draw(l, &g, s) }
        }
        .aspectRatio(turned ? 1 / ratio : ratio, contentMode: .fit)
        .accessibilityHidden(true)
    }

    private static func color(_ c: Character) -> Color {
        switch c {
        case "k": return Color(white: 0.09)
        case "b": return Color(red: 0.16, green: 0.30, blue: 0.78)
        case "w": return Color(white: 0.93)
        case "t": return Color(red: 0.06, green: 0.56, blue: 0.60)
        case "c": return Color(red: 0.33, green: 0.70, blue: 0.90)
        case "o": return Color(red: 0.93, green: 0.55, blue: 0.14)
        case "r": return Color(red: 0.78, green: 0.14, blue: 0.16)
        default: return Color(white: 0.74)
        }
    }

    private func draw(_ l: BoardLayout?, _ g: inout GraphicsContext, _ s: CGSize) {
        let unit = min(s.width, s.height) / 100
        let mask = l?.mask == "k" ? Color(white: 0.17) : l?.mask == "u" ? Color(red: 0.08, green: 0.30, blue: 0.58) : Color(red: 0.07, green: 0.40, blue: 0.26)
        func fill(_ r: CGRect, _ c: Color, _ radius: CGFloat = 0) { g.fill(Path(roundedRect: r, cornerRadius: radius * unit), with: .color(c)) }
        // Ports stick out past the top edge, so the board itself starts a little lower.
        var pcb = Path(roundedRect: CGRect(x: 0, y: s.height * 0.02, width: s.width, height: s.height * 0.98), cornerRadius: 1.5 * unit)
        for p in l?.parts ?? [] where p.kind == .cutout {
            pcb = pcb.subtracting(Path(CGRect(x: p.rect.minX * s.width, y: p.rect.minY * s.height, width: p.rect.width * s.width, height: p.rect.height * s.height)))
        }
        g.fill(pcb, with: .color(mask))
        g.stroke(pcb, with: .color(.white.opacity(0.28)), lineWidth: max(0.5, 0.5 * unit))
        guard let l else {
            let side = 26 * unit
            fill(CGRect(x: (s.width - side) / 2, y: (s.height - side) / 2, width: side, height: side), Color(white: 0.10), 1.5)
            return
        }
        for p in l.parts {
            let r = CGRect(x: p.rect.minX * s.width, y: p.rect.minY * s.height, width: p.rect.width * s.width, height: p.rect.height * s.height)
            let c = Self.color(p.colors.first ?? "s"), short = min(r.width, r.height)
            switch p.kind {
            case .cutout: break
            case .memory, .flatMemory:
                let flat = p.kind == .flatMemory, n = CGFloat(p.colors.count), step = (flat ? r.height : r.width) / n
                for (i, k) in p.colors.enumerated() {
                    let at = CGFloat(i) * step + step * 0.14, thick = step * 0.72
                    let slot = flat ? CGRect(x: r.minX, y: r.minY + at, width: r.width, height: thick) : CGRect(x: r.minX + at, y: r.minY, width: thick, height: r.height)
                    fill(slot, Self.color(k), 0.4)
                    if k == "k" && l.mask == "k" { g.stroke(Path(slot), with: .color(.white.opacity(0.22)), lineWidth: 0.5) }
                    let clip = (flat ? r.width : r.height) * 0.035
                    for end in [0, 1] as [CGFloat] {
                        fill(flat ? CGRect(x: r.minX + end * (r.width - clip), y: slot.minY, width: clip, height: thick)
                                  : CGRect(x: slot.minX, y: r.minY + end * (r.height - clip), width: thick, height: clip), Color(white: 0.85))
                    }
                }
            case .socket, .plasticSocket:
                let metal = p.kind == .socket
                fill(r, metal ? Color(white: 0.78) : Color(white: 0.12), 2)
                fill(r.insetBy(dx: short * 0.14, dy: short * 0.16), Color(white: metal ? 0.14 : 0.26), 1)
                fill(r.insetBy(dx: r.width * 0.36, dy: r.height * 0.36), Color(red: 0.86, green: 0.72, blue: 0.38))
            case .heatsink:
                let dark = p.colors.first == "k"
                fill(r, Color(white: dark ? 0.07 : 0.80), 1)
                var fins = Path()
                let gap = max(3 * unit, 2), wide = r.width > r.height
                for d in stride(from: gap, to: wide ? r.width : r.height, by: gap) {
                    fins.move(to: wide ? CGPoint(x: r.minX + d, y: r.minY) : CGPoint(x: r.minX, y: r.minY + d))
                    fins.addLine(to: wide ? CGPoint(x: r.minX + d, y: r.maxY) : CGPoint(x: r.maxX, y: r.minY + d))
                }
                g.stroke(fins, with: .color(dark ? .white.opacity(0.20) : .black.opacity(0.28)), lineWidth: max(0.5, 0.7 * unit))
            case .slot:
                fill(r, c, 0.4)
                let groove = r.width > r.height ? r.insetBy(dx: r.width * 0.04, dy: r.height * 0.36) : r.insetBy(dx: r.width * 0.36, dy: r.height * 0.04)
                fill(groove, p.colors.first == "k" ? .white.opacity(0.30) : .black.opacity(0.75))
            case .battery:
                let d = min(r.width, r.height)
                g.fill(Path(ellipseIn: CGRect(x: r.midX - d / 2, y: r.midY - d / 2, width: d, height: d)), with: .color(Color(white: 0.84)))
            case .port, .connector:
                fill(r, c, 0.5)
                g.stroke(Path(roundedRect: r, cornerRadius: 0.5 * unit), with: .color(p.colors.first == "k" ? .white.opacity(0.25) : .black.opacity(0.35)), lineWidth: 0.5)
            }
        }
    }
}

/// A board with its name: under it on the bench, beside it on the stick.
struct BoardTile: View {
    var result: ScanResult
    var detail: String
    var nameSize: CGFloat = 12
    var beside = false
    var blocked = false
    var marked = false

    var body: some View {
        let stack = beside ? AnyLayout(HStackLayout(spacing: 10)) : AnyLayout(VStackLayout(alignment: .leading, spacing: 5))
        stack {
            BoardArt(board: result.catalog.displayName)
                .saturation(blocked ? 0 : 1).opacity(blocked ? 0.55 : 1)
                .shadow(color: .black.opacity(0.4), radius: 4, y: 3)
                .overlay {
                    if blocked {
                        Text("CAN'T USE").font(.system(size: nameSize, weight: .heavy)).foregroundStyle(.black).fixedSize()
                            .padding(.horizontal, 8).padding(.vertical, 3).background(Color.alarm)
                    }
                }
                .overlay { if marked { RoundedRectangle(cornerRadius: 6).strokeBorder(Color.esd, lineWidth: 3).padding(-6) } }
                .frame(maxWidth: beside ? 92 : .infinity, maxHeight: .infinity)
            VStack(alignment: .leading, spacing: 1) {
                Text(result.catalog.displayName).font(.board(nameSize, .bold)).lineLimit(beside ? 2 : 1).minimumScaleFactor(0.6)
                if !detail.isEmpty { Text(detail).font(.system(size: max(10, nameSize - 2))).foregroundStyle(Color.dim).lineLimit(1) }
            }
            .frame(maxWidth: beside ? nil : .infinity, alignment: .leading)
        }
        .foregroundStyle(.white)
        .contentShape(Rectangle())
    }
}
