// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "StickFlash",
    platforms: [.macOS(.v14)],
    products: [
        .executable(name: "StickFlash", targets: ["StickFlash"]),
        .executable(name: "stickflash-cli", targets: ["StickFlashCLI"]),
    ],
    targets: [
        .target(name: "StickFlashCore"),
        .executableTarget(name: "StickFlash", dependencies: ["StickFlashCore"]),
        .executableTarget(name: "StickFlashCLI", dependencies: ["StickFlashCore"]),
        .testTarget(name: "StickFlashCoreTests", dependencies: ["StickFlashCore"]),
    ],
    swiftLanguageModes: [.v5]
)
