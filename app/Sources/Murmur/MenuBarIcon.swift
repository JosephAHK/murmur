import AppKit

/// Murmur's mark for the menu bar: the app icon's rounded square with the five bars cut out of it.
enum MenuBarIcon {
    private static let heights: [CGFloat] = [0.34, 0.62, 1.0, 0.62, 0.34]   // same as the app icon

    /// Monochrome template (macOS tints it for light/dark menu bars). `hollow` = outline only, for "working".
    static func template(hollow: Bool = false) -> NSImage {
        let img = NSImage(size: NSSize(width: 18, height: 18), flipped: false) { rect in
            let square = rect.insetBy(dx: 1.5, dy: 1.5)
            let shape = NSBezierPath(roundedRect: square, xRadius: 4.2, yRadius: 4.2)
            NSColor.black.setFill()
            NSColor.black.setStroke()
            if hollow {
                shape.lineWidth = 1.4
                shape.stroke()
                bars(in: square).forEach { $0.fill() }
            } else {
                shape.fill()
                // knock the bars out of the filled square
                NSGraphicsContext.current?.compositingOperation = .destinationOut
                bars(in: square).forEach { $0.fill() }
                NSGraphicsContext.current?.compositingOperation = .sourceOver
            }
            return true
        }
        img.isTemplate = true
        return img
    }

    /// Full-colour mark (the app icon's indigo) shown while recording.
    static func active() -> NSImage {
        let img = NSImage(size: NSSize(width: 18, height: 18), flipped: false) { rect in
            let square = rect.insetBy(dx: 1.5, dy: 1.5)
            NSColor(red: 0.31, green: 0.23, blue: 0.91, alpha: 1).setFill()
            NSBezierPath(roundedRect: square, xRadius: 4.2, yRadius: 4.2).fill()
            NSColor(red: 0.97, green: 0.95, blue: 0.91, alpha: 1).setFill()
            bars(in: square).forEach { $0.fill() }
            return true
        }
        img.isTemplate = false
        return img
    }

    private static func bars(in square: NSRect) -> [NSBezierPath] {
        let w: CGFloat = 1.6, gap: CGFloat = 1.15
        let total = CGFloat(heights.count) * w + CGFloat(heights.count - 1) * gap
        var x = square.midX - total / 2
        let maxH = square.height * 0.62
        return heights.map { h in
            let bh = max(w, maxH * h)
            let r = NSRect(x: x, y: square.midY - bh / 2, width: w, height: bh)
            x += w + gap
            return NSBezierPath(roundedRect: r, xRadius: w / 2, yRadius: w / 2)
        }
    }
}
