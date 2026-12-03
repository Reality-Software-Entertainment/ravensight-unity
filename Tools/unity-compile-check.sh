#!/usr/bin/env bash
#
# Compiles every Runtime source, the MonoBehaviour layer and the playtest
# Input System part included, against the engine assemblies of an installed
# Unity Editor and the Input System package that Editor bundles, with no
# Unity licence and no Unity process. Three passes:
#   1. a macOS player with the Input System on (ENABLE_INPUT_SYSTEM),
#   2. a macOS player on the old Input Manager only (ENABLE_LEGACY_INPUT_MANAGER),
#   3. a WebGL player (UNITY_WEBGL), for the jslib imports.
# It proves the code builds against the real APIs; it does not run it.
#
# Usage: Tools/unity-compile-check.sh [path/to/Unity/Hub/Editor/<version>]
# Exit codes: 0 compiled, 1 compile errors, 2 no dotnet or no Unity Editor.

set -u
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
EDITOR_DIR="${1:-${UNITY_EDITOR_DIR:-}}"
if [ -z "$EDITOR_DIR" ]; then
  EDITOR_DIR="$(ls -d /Applications/Unity/Hub/Editor/*/ 2>/dev/null | sort -V | tail -1)"
fi
EDITOR_DIR="${EDITOR_DIR%/}"
MANAGED="$EDITOR_DIR/Unity.app/Contents/Resources/Scripting/Managed"
PACKAGES="$EDITOR_DIR/Unity.app/Contents/Resources/PackageManager/Editor"
if ! command -v dotnet >/dev/null 2>&1; then echo "dotnet not found."; exit 2; fi
if [ ! -f "$MANAGED/UnityEngine/UnityEngine.CoreModule.dll" ]; then echo "No Unity Editor at $EDITOR_DIR."; exit 2; fi
INPUT_TGZ="$(ls "$PACKAGES"/com.unity.inputsystem-*.tgz 2>/dev/null | sort -V | tail -1)"
if [ -z "$INPUT_TGZ" ]; then echo "The Editor bundles no Input System package."; exit 2; fi
VERSION="$(basename "$EDITOR_DIR")"
echo "Unity $VERSION, $(basename "$INPUT_TGZ")"

OUT="$(mktemp -d)"
[ -n "${KEEP_OUT:-}" ] || trap 'rm -rf "$OUT"' EXIT
tar -xzf "$INPUT_TGZ" -C "$OUT"

REFS=""
for dll in "$MANAGED"/UnityEngine/*.dll; do
  REFS="$REFS<Reference Include=\"$dll\"><Private>false</Private></Reference>"
done

# The engine's own defines for this version (6000.x), as Unity sets them for a player.
COMMON="UNITY_6000_0_OR_NEWER;UNITY_2023_1_OR_NEWER;UNITY_2022_3_OR_NEWER;UNITY_2022_2_OR_NEWER;UNITY_2022_1_OR_NEWER;UNITY_2021_3_OR_NEWER;UNITY_2021_2_OR_NEWER;UNITY_2021_1_OR_NEWER;UNITY_2020_3_OR_NEWER;UNITY_2020_2_OR_NEWER;UNITY_2020_1_OR_NEWER;UNITY_2019_4_OR_NEWER;UNITY_2019_3_OR_NEWER;UNITY_2019_2_OR_NEWER;UNITY_2019_1_OR_NEWER;UNITY_2018_4_OR_NEWER;UNITY_2018_3_OR_NEWER;UNITY_2018_2_OR_NEWER;UNITY_2018_1_OR_NEWER;UNITY_INPUT_SYSTEM_ENABLE_PHYSICS;UNITY_INPUT_SYSTEM_ENABLE_PHYSICS2D;UNITY_INPUT_SYSTEM_PLATFORM_SCROLL_DELTA"

project() { # name, defines, compile items, extra properties
  mkdir -p "$OUT/$1"
  cat > "$OUT/$1/$1.csproj" <<CSPROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <NoWarn>CS0618;CS0649;CS0414;CS0169;CS0067;CS0108;CS0219;CS0162;CS8632;CS0672;CS1998;CS0436</NoWarn>
    <DefineConstants>$COMMON;$2</DefineConstants>
    <AssemblyName>$4</AssemblyName>
    <OutputPath>$OUT/$1/bin</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>$REFS</ItemGroup>
  <ItemGroup>$3</ItemGroup>
</Project>
CSPROJ
}

build() { # project name; prints errors only
  local log="$OUT/$1/build.log"
  if dotnet build "$OUT/$1/$1.csproj" -v quiet --nologo -clp:ErrorsOnly >"$log" 2>&1; then return 0; fi
  grep -E "error" "$log" | sed -E 's#^.*/(Runtime/[^(]+)#\1#' | sort -u | head -40
  return 1
}

ref() { echo "<Reference Include=\"$1\"><Private>false</Private></Reference>"; }

STATUS=0
pass() { # label, defines, with the Input System (yes|no)
  local label="$1" defines="$2" input="$3" extra=""
  echo "== $label ($defines)"
  if [ "$input" = "yes" ]; then
    # The package as its own assembly, so the engine's InternalsVisibleTo for Unity.InputSystem applies.
    project "IS$label" "$defines" "<Compile Include=\"$OUT/package/InputSystem/**/*.cs\" Exclude=\"$OUT/package/InputSystem/Editor/**\" />" "Unity.InputSystem"
    if ! build "IS$label"; then echo "   the Input System package itself did not compile with these defines"; STATUS=1; return; fi
    extra="$(ref "$OUT/IS$label/bin/Unity.InputSystem.dll")"
  fi
  project "Core$label" "$defines" "<Compile Include=\"$ROOT/Runtime/Core/*.cs\" />" "RealitySE.Ravensight.Core"
  build "Core$label" || { echo "   FAILED (Core)"; STATUS=1; return; }
  local core; core="$(ref "$OUT/Core$label/bin/RealitySE.Ravensight.Core.dll")"
  project "Main$label" "$defines" "<Compile Include=\"$ROOT/Runtime/*.cs\" />$core" "RealitySE.Ravensight"
  build "Main$label" || { echo "   FAILED (RealitySE.Ravensight)"; STATUS=1; return; }
  if [ "$input" = "yes" ]; then
    local main; main="$(ref "$OUT/Main$label/bin/RealitySE.Ravensight.dll")"
    project "Input$label" "$defines" "<Compile Include=\"$ROOT/Runtime/InputSystem/*.cs\" />$core$main$extra" "RealitySE.Ravensight.Playtest.InputSystem"
    build "Input$label" || { echo "   FAILED (RealitySE.Ravensight.Playtest.InputSystem)"; STATUS=1; return; }
  fi
  echo "   compiled"
}
pass MacInputSystem "UNITY_STANDALONE;UNITY_STANDALONE_OSX;ENABLE_INPUT_SYSTEM;RAVENSIGHT_INPUT_SYSTEM;ENABLE_MONO" yes
pass MacBoth "UNITY_STANDALONE;UNITY_STANDALONE_OSX;ENABLE_INPUT_SYSTEM;ENABLE_LEGACY_INPUT_MANAGER;RAVENSIGHT_INPUT_SYSTEM;ENABLE_IL2CPP" yes
pass MacLegacy "UNITY_STANDALONE;UNITY_STANDALONE_OSX;ENABLE_LEGACY_INPUT_MANAGER" no
pass WebGL "UNITY_WEBGL;ENABLE_INPUT_SYSTEM;RAVENSIGHT_INPUT_SYSTEM;ENABLE_IL2CPP" yes
exit $STATUS
