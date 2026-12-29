// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "WatchRemote",
    platforms: [.macOS(.v14), .watchOS(.v10)],
    targets: [
        .target(name: "RemoteCore", path: "Sources/Core"),
        .testTarget(name: "RemoteTests", dependencies: ["RemoteCore"], path: "Tests")
    ]
)
