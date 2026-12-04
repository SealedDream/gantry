// render-centred.swift <in.svg> <width> <height> <icon-px> <out.png>: draw an SVG at icon-px × icon-px, centred on a
// transparent width × height canvas (the MSIX Store tiles, which want padding around the mark). Same renderer as render-png.swift.
import AppKit
let a = CommandLine.arguments
guard a.count == 6, let svg = NSImage(contentsOfFile: a[1]), let w = Int(a[2]), let h = Int(a[3]), let px = Int(a[4]), px <= min(w, h),
      let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8, samplesPerPixel: 4,
                                 hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else {
    FileHandle.standardError.write("usage: render-centred.swift <in.svg> <width> <height> <icon-px> <out.png>\n".data(using: .utf8)!); exit(1)
}
NSGraphicsContext.saveGraphicsState()
NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
NSGraphicsContext.current?.imageInterpolation = .high
svg.draw(in: NSRect(x: (w - px) / 2, y: (h - px) / 2, width: px, height: px))
NSGraphicsContext.restoreGraphicsState()
try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: a[5]))
