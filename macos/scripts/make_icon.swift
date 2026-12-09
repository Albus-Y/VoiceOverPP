import AppKit

let destination = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
for size in [16, 32, 128, 256, 512] {
    for multiplier in [1, 2] {
        let pixels = size * multiplier
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels,
                                      bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                      isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        let context = NSGraphicsContext(bitmapImageRep: bitmap)!
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = context
        context.cgContext.scaleBy(x: CGFloat(pixels) / 1024, y: CGFloat(pixels) / 1024)
        let background = NSBezierPath(roundedRect: NSRect(x: 55, y: 55, width: 914, height: 914), xRadius: 200, yRadius: 200)
        NSGradient(starting: NSColor(srgbRed: 0.19, green: 0.18, blue: 0.23, alpha: 1),
                   ending: NSColor(srgbRed: 0.095, green: 0.095, blue: 0.12, alpha: 1))!.draw(in: background, angle: 90)
        NSColor(srgbRed: 201/255, green: 185/255, blue: 248/255, alpha: 1).setFill()
        for (index, height) in [152.0, 330.0, 532.0, 355.0, 178.0].enumerated() {
            NSBezierPath(roundedRect: NSRect(x: 210 + Double(index) * 133, y: 512 - height / 2,
                                             width: 72, height: height), xRadius: 36, yRadius: 36).fill()
        }
        NSGraphicsContext.restoreGraphicsState()
        let suffix = multiplier == 2 ? "@2x" : ""
        try bitmap.representation(using: .png, properties: [:])!.write(to: destination.appendingPathComponent("icon_\(size)x\(size)\(suffix).png"))
    }
}
