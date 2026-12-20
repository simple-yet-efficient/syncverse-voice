#!/usr/bin/env bash
# Licence-free compile check + EditMode test run for com.syncverse.voice, using the Roslyn compiler, the managed Unity
# assemblies and the .NET runtime inside the GameCI editor image. No Unity project, no licence.
#
#   docker run --rm -v "$PWD:/pkg" -v "/path/to/syncverse-unity:/sdk" -w /pkg \
#       unityci/editor:ubuntu-6000.3.30f1-webgl-4 bash "Tools~/compile-check.sh"
#
# The SDK's package.json version decides SYNCVERSE_VOICE_GRANT like the asmdef's versionDefines (>= 0.3.0).
# Works with the 2021.3 image too (unityci/editor:ubuntu-2021.3.41f1-webgl-3). It compiles the package for the WebGL,
# Standalone, Android and iOS players (the platform #if branches differ) and for the editor, then runs Tests/Editor
# with a tiny NUnit-attribute runner on the image's .NET runtime. Output: Tools~/out (ignored by Unity and git).
# It cannot catch Unity-only problems (prefab import, audio thread behaviour, IL2CPP stripping, the jslib at link
# time): those need the editor and devices.
set -euo pipefail
U=/opt/unity/Editor/Data
SDK=${SDK:-/sdk}
OUT="Tools~/out"
rm -rf "$OUT"; mkdir -p "$OUT"
CSC=("$U/NetCoreRuntime/dotnet" "$U/DotNetSdkRoslyn/csc.dll" -nologo -noconfig -nostdlib -langversion:9.0 -nowarn:CS0649,CS0169,CS0414,CS1591,CS0618,CS0162,CS0429)
BASE=(-r:"$U/NetStandard/ref/2.1.0/netstandard.dll")
for f in "$U"/NetStandard/compat/2.1.0/shims/netfx/*.dll "$U"/NetStandard/compat/2.1.0/shims/netstandard/*.dll; do [ -f "$f" ] && BASE+=(-r:"$f"); done
ENGINE=(); for f in "$U"/Managed/UnityEngine/UnityEngine.*Module.dll; do ENGINE+=(-r:"$f"); done
EDITOR=(); for f in "$U"/Managed/UnityEngine/UnityEditor.*Module.dll; do EDITOR+=(-r:"$f"); done
NEWTON="$U/Managed/Newtonsoft.Json.dll"
# Unity 6 images ship NUnit as a built-in package; 2021.3 images do not (pass one with -e NUNIT=/path/in/container).
NUNIT=${NUNIT:-$U/Resources/PackageManager/BuiltInPackages/com.unity.ext.nunit/net40/unity-custom/nunit.framework.dll}
CONCENTUS="Runtime/Plugins/Concentus/Concentus.dll"
UGUI="$U/Resources/PackageManager/BuiltInPackages/com.unity.ugui"
UGUI_VERSION=$(grep -o '"version": *"[^"]*"' "$UGUI/package.json" | head -1 | grep -o '[0-9][0-9.]*')
if [[ "$UGUI_VERSION" == 2.* ]]; then
  VERSION_DEFINES="UNITY_6000_0_OR_NEWER;UNITY_2023_1_OR_NEWER;UNITY_2022_3_OR_NEWER;UNITY_2022_2_OR_NEWER;UNITY_2022_1_OR_NEWER;UNITY_2021_3_OR_NEWER"
else
  VERSION_DEFINES="UNITY_2021_3_OR_NEWER;UNITY_2021_3"
fi
COMMON="$VERSION_DEFINES;UNITY_2021_2_OR_NEWER;UNITY_2021_1_OR_NEWER;UNITY_2020_1_OR_NEWER;UNITY_2019_4_OR_NEWER;CSHARP_7_3_OR_NEWER;NET_STANDARD_2_0;NET_STANDARD;NET_STANDARD_2_1;ENABLE_LEGACY_INPUT_MANAGER"
echo "image: ugui $UGUI_VERSION"
# Runtime/SyncVerse.Voice.asmdef versionDefines: SYNCVERSE_VOICE_GRANT when com.syncverse.unity >= 0.3.0 (voice grants).
SDK_VERSION=$(grep -o '"version": *"[^"]*"' "$SDK/package.json" | head -1 | grep -o '[0-9][0-9.]*')
if [ "$(printf '%s\n' 0.3.0 "$SDK_VERSION" | sort -V | head -1)" = "0.3.0" ]; then
  COMMON="$COMMON;SYNCVERSE_VOICE_GRANT"
  echo "sdk: com.syncverse.unity $SDK_VERSION (SYNCVERSE_VOICE_GRANT)"
else
  echo "sdk: com.syncverse.unity $SDK_VERSION (no voice grants: ticket path)"
fi

cs () { find "$@" -name '*.cs' 2>/dev/null | sort; }

build () { # cfg defines [extra refs...]
  local cfg=$1 defs=$2; shift 2
  local d="$OUT/$cfg"; mkdir -p "$d"
  local refs=("${BASE[@]}" "${ENGINE[@]}" "$@")
  echo "== $cfg: SyncVerse (dependency, from $SDK)"
  "${CSC[@]}" -t:library -unsafe -define:"$defs" -out:"$d/SyncVerse.dll" "${refs[@]}" -r:"$NEWTON" \
    $(cs "$SDK/Runtime" "$SDK/ThirdParty/SimpleWebTransport/Runtime")
  echo "== $cfg: SyncVerse.Voice"
  "${CSC[@]}" -t:library -define:"$defs" -out:"$d/SyncVerse.Voice.dll" "${refs[@]}" -r:"$d/SyncVerse.dll" -r:"$CONCENTUS" $(cs Runtime)
  echo "== $cfg: sample (Samples~/VoiceDemo)"
  "${CSC[@]}" -t:library -define:"$defs" -out:"$d/VoiceDemo.dll" "${refs[@]}" -r:"$d/SyncVerse.dll" -r:"$d/SyncVerse.Voice.dll" $(cs "Samples~/VoiceDemo")
}

build player-webgl "$COMMON;UNITY_WEBGL;ENABLE_IL2CPP"
build player-standalone "$COMMON;UNITY_STANDALONE;UNITY_STANDALONE_WIN;ENABLE_MONO"
build player-android "$COMMON;UNITY_ANDROID;ENABLE_IL2CPP"
build player-ios "$COMMON;UNITY_IOS;ENABLE_IL2CPP"
build editor "$COMMON;UNITY_WEBGL;UNITY_EDITOR;UNITY_EDITOR_LINUX;ENABLE_MONO;UNITY_INCLUDE_TESTS" "${EDITOR[@]}"
E="$OUT/editor"
# The panels build on the SDK's editor kit (SyncVerse.Editor grants this package its internals).
echo "== editor: SyncVerse.Editor (dependency, from $SDK)"
"${CSC[@]}" -t:library -define:"$COMMON;UNITY_EDITOR" -out:"$E/SyncVerse.Editor.dll" "${BASE[@]}" "${ENGINE[@]}" "${EDITOR[@]}" \
  -r:"$E/SyncVerse.dll" -r:"$NEWTON" $(cs "$SDK/Editor")
echo "== editor: SyncVerse.Voice.Editor"
"${CSC[@]}" -t:library -define:"$COMMON;UNITY_EDITOR;UNITY_WEBGL" -out:"$E/SyncVerse.Voice.Editor.dll" "${BASE[@]}" "${ENGINE[@]}" "${EDITOR[@]}" \
  -r:"$E/SyncVerse.dll" -r:"$E/SyncVerse.Voice.dll" -r:"$E/SyncVerse.Editor.dll" $(cs Editor)
echo "== editor (iOS target): SyncVerse.Voice.Editor"
# Own folder, same file name: the assembly name must stay SyncVerse.Voice.Editor for the SDK's InternalsVisibleTo.
mkdir -p "$OUT/ios"
"${CSC[@]}" -t:library -define:"$COMMON;UNITY_EDITOR;UNITY_IOS" -out:"$OUT/ios/SyncVerse.Voice.Editor.dll" "${BASE[@]}" "${ENGINE[@]}" "${EDITOR[@]}" \
  -r:"$E/SyncVerse.dll" -r:"$E/SyncVerse.Voice.dll" -r:"$E/SyncVerse.Editor.dll" $(cs Editor)
if [ ! -f "$NUNIT" ]; then echo "COMPILE OK (tests skipped: no nunit.framework.dll in this image; set NUNIT)"; exit 0; fi
echo "== editor: SyncVerse.Voice.Tests.Editor"
"${CSC[@]}" -t:library -define:"$COMMON;UNITY_EDITOR;UNITY_INCLUDE_TESTS" -out:"$E/SyncVerse.Voice.Tests.Editor.dll" "${BASE[@]}" "${ENGINE[@]}" "${EDITOR[@]}" \
  -r:"$E/SyncVerse.dll" -r:"$E/SyncVerse.Voice.dll" -r:"$E/SyncVerse.Editor.dll" -r:"$E/SyncVerse.Voice.Editor.dll" -r:"$CONCENTUS" -r:"$NUNIT" $(cs Tests/Editor)
echo "COMPILE OK"

# Optional: the native Pro backend against the LiveKit Unity SDK source (-v /path/to/client-sdk-unity:/livekit).
LIVEKIT=${LIVEKIT:-/livekit}
if [ -d "$LIVEKIT/Runtime" ]; then
  L="$OUT/livekit"; mkdir -p "$L"
  LKREFS=(); for f in "$LIVEKIT"/Runtime/Plugins/*.dll; do LKREFS+=(-r:"$f"); done
  echo "== livekit: LiveKit SDK (from $LIVEKIT)"
  "${CSC[@]}" -t:library -unsafe -define:"$COMMON;UNITY_STANDALONE;UNITY_STANDALONE_LINUX;ENABLE_MONO" -out:"$L/LiveKit.dll" -nowarn:CS0067,CS0108,CS0219,CS0168,CS8632 \
    "${BASE[@]}" "${ENGINE[@]}" "${LKREFS[@]}" -r:"$NEWTON" $(cs "$LIVEKIT/Runtime/Scripts")
  echo "== livekit: SyncVerse.Voice with SYNCVERSE_VOICE_LIVEKIT"
  "${CSC[@]}" -t:library -define:"$COMMON;UNITY_STANDALONE;ENABLE_MONO;SYNCVERSE_VOICE_LIVEKIT" -out:"$L/SyncVerse.Voice.dll" "${BASE[@]}" "${ENGINE[@]}" \
    -r:"$OUT/player-standalone/SyncVerse.dll" -r:"$CONCENTUS" -r:"$L/LiveKit.dll" "${LKREFS[@]}" $(cs Runtime)
  echo "LIVEKIT BACKEND COMPILE OK"
fi

if command -v node >/dev/null 2>&1; then
  echo "== jslib syntax"
  for f in Runtime/Plugins/WebGL/*.jslib; do
    node -e 'const fs=require("fs");new Function("autoAddDeps","mergeInto","LibraryManager",fs.readFileSync(process.argv[1],"utf8"))' "$f"
    echo "ok $f"
  done
fi

echo "== EditMode tests (outside the editor)"
"${CSC[@]}" -t:exe -out:"$E/Runner.dll" "${BASE[@]}" "Tools~/TestRunner/Runner.cs"
NET=$(ls "$U/NetCoreRuntime/shared/Microsoft.NETCore.App" | head -1)
printf '{"runtimeOptions":{"tfm":"net6.0","framework":{"name":"Microsoft.NETCore.App","version":"%s"},"rollForward":"LatestMajor"}}' "$NET" > "$E/Runner.runtimeconfig.json"
cp "$NUNIT" "$CONCENTUS" "$E/"
"$U/NetCoreRuntime/dotnet" "$E/Runner.dll" "$E/SyncVerse.Voice.Tests.Editor.dll" "$U/Managed/UnityEngine"
echo "TESTS OK"
