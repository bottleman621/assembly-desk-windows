import AVFoundation
import ImageIO

// macOS only. Exports the reference frames used by the tests:
// ExportFrames recording.mov output-folder
@main struct ExportFrames {
    static let stamps = ["0","2.5","3.9","6","7","7.5","8.05","8.5","10","11","11.5","12","13.5","14.5","14.883","15","15.5","16",
        "17.2","18.33","19","20","20.67","22.67","23","23.67","24","24.45","25","27","28","29","30","31","32","33","34","35","36","37"]
    static func main() async throws {
        let movie = AVAssetImageGenerator(asset: AVURLAsset(url: URL(fileURLWithPath: CommandLine.arguments[1])))
        movie.appliesPreferredTrackTransform = true
        movie.requestedTimeToleranceBefore = CMTime(value: 1, timescale: 24)
        movie.requestedTimeToleranceAfter = CMTime(value: 1, timescale: 24)
        let folder = URL(fileURLWithPath: CommandLine.arguments[2])
        for s in stamps {
            let image = try await movie.image(at: CMTime(seconds: Double(s)!, preferredTimescale: 6000)).image
            guard let srgb = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0,
                                       space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)
            else { fatalError() }
            srgb.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
            let out = CGImageDestinationCreateWithURL(folder.appendingPathComponent(s + ".png") as CFURL, "public.png" as CFString, 1, nil)!
            CGImageDestinationAddImage(out, srgb.makeImage()!, nil)
            guard CGImageDestinationFinalize(out) else { fatalError("Could not write \(s)") }
        }
    }
}
