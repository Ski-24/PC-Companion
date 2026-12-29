#!/bin/bash
# Run from a Mac with Xcode and .NET 8. The fake audio host listens on loopback only.
set -euo pipefail
cd "$(dirname "$0")/.."
sim=""
if [[ $# -ne 0 ]]; then
    if [[ $# -ne 2 || $1 != --simulator ]]; then
        echo "Usage: $0 [--simulator BOOTED_WATCH_UDID]" >&2
        exit 2
    fi
    sim=$2
    xcrun simctl list devices booted | grep -F "($sim) (Booted)" >/dev/null
fi

work=$(mktemp -d)
host=""
installed=""
app=com.ski24.pccompanion.simcheck.watchkitapp
cleanup() {
    if [[ -n $host ]]; then
        kill "$host" 2>/dev/null || true
        wait "$host" 2>/dev/null || true
    fi
    if [[ -n $installed ]]; then xcrun simctl uninstall "$sim" "$app" || true; fi
    rm -rf "$work"
}
trap cleanup EXIT
dotnet build Tests/WatchRemoteTests -c Release
if [[ -z $sim ]]; then
    swift build --package-path Watch --build-tests
else
    # Reuse the real project and storage client in a disposable simulator host.
    # No local developer configuration, credentials or production UI are copied.
    mkdir -p "$work/PCCompanion.xcodeproj" "$work/Sources/App"
    cp -R Watch/PCCompanion.xcodeproj/{project.pbxproj,xcshareddata} "$work/PCCompanion.xcodeproj/"
    cp Watch/Watch.xcconfig "$work/"
    cp -R Watch/Sources/Core "$work/Sources/"
    cp -R Watch/Sources/App/{Assets.xcassets,Keychain.swift} Watch/SimulatorTests/PairingCheck.swift "$work/Sources/App/"
    xcodebuild -quiet -project "$work/PCCompanion.xcodeproj" -scheme PCCompanion \
        -derivedDataPath "$work/Derived" -configuration Debug -destination "platform=watchOS Simulator,id=$sim" \
        PRODUCT_BUNDLE_IDENTIFIER="$app" OTHER_SWIFT_FLAGS='$(inherited) -D PAIRING_CHECK' build
    xcrun simctl install "$sim" "$work/Derived/Build/Products/Debug-watchsimulator/PCCompanion.app"
    installed=yes
fi

dotnet Tests/WatchRemoteTests/bin/Release/net8.0/WatchRemoteTests.dll --interop >"$work/log" 2>&1 &
host=$!
for i in {1..150}; do
    grep -q '^READY ' "$work/log" && break
    kill -0 "$host" 2>/dev/null || break
    sleep 0.1
done
pin=$(awk '/^READY / {print $2}' "$work/log")
if [[ -z $pin ]]; then cat "$work/log"; exit 1; fi
if [[ -z $sim ]]; then
    WATCH_TEST_FINGERPRINT="$pin" swift test --package-path Watch --skip-build
else
    result="$(xcrun simctl get_app_container "$sim" "$app" data)/Documents/test-result.txt"
    for stage in --pair --relaunch; do
        rm -f "$result"
        SIMCTL_CHILD_EXPECTED_FINGERPRINT="$pin" xcrun simctl launch --terminate-running-process "$sim" "$app" "$stage"
        for i in {1..150}; do
            [[ -s $result ]] && break
            sleep 0.1
        done
        if [[ ! -s $result ]]; then echo "No result for $stage" >&2; exit 1; fi
        cat "$result"
        echo
        grep -q '^PASS' "$result"
    done
fi
