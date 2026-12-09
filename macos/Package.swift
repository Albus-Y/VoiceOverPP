// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "ContinuousReader",
    platforms: [.macOS(.v14)],
    products: [
        .library(name: "ReaderCore", targets: ["ReaderCore"]),
        .executable(name: "ContinuousReader", targets: ["ReaderMac"])
    ],
    targets: [
        .target(name: "ReaderCore"),
        .executableTarget(name: "ReaderMac", dependencies: ["ReaderCore"], resources: [.copy("help")]),
        .executableTarget(name: "ReaderCoreTests", dependencies: ["ReaderCore"], path: "Tests/ReaderCoreTests")
    ]
)
