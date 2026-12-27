// swift-tools-version: 5.9
import PackageDescription

#if arch(arm64)
let sodium = "/opt/homebrew/opt/libsodium"
#else
let sodium = "/usr/local/opt/libsodium"
#endif

let package = Package(
    name: "Molo",
    platforms: [.macOS("27.0")],
    dependencies: [
        .package(url: "https://github.com/migueldeicaza/SwiftTerm.git", exact: "1.99.6")
    ],
    targets: [
        .target(name: "CLogin"),
        .target(name: "CScrypt", cSettings: [.unsafeFlags(["-I" + sodium + "/include"])],
                linkerSettings: [.unsafeFlags([sodium + "/lib/libsodium.a"])]),
        .executableTarget(name: "Molo", dependencies: ["SwiftTerm", "CScrypt", "CLogin"]),
        .testTarget(name: "MoloTests", dependencies: ["Molo"])
    ]
)
