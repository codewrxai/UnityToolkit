#!/usr/bin/env bash
# Builds the UnityToolkit test project as a DEVELOPMENT WebGL player into UnityToolkit/Export/ (the Unity WebGL game
# platform; never inside a starter template).
#
#   UnityToolkit/Tools/build-webgl.sh [output-folder]
#
# 1. Creates the project's WebGL build profile once (Assets/Settings/Build Profiles), with the Unity CLI.
# 2. Builds with Codewrx.TestProject.Editor.WebGLPlayerBuild.Build, which writes the bridge settings asset
#    (allowed host origins), sets the CodewrxBridge template and gzip (gzip applies to release builds only) and builds
#    the profile as a development player — which Unity never compresses, so Export/ holds plain .wasm / .data files.
# 3. Judges the result from the build log as well as the exit code: a failed player build can exit 0.
#
# Serve the result with: node UnityToolkit/Tools/serve-export.mjs   (port 8960)
set -euo pipefail

TOOLS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOLKIT_DIR="$(dirname "$TOOLS_DIR")"
PROJECT_DIR="$TOOLKIT_DIR/TestProject"
OUTPUT_DIR="${1:-$TOOLKIT_DIR/Export}"
UNITY_CLI="${UNITY_CLI:-$HOME/.unity/bin/unity}"
PROFILE_DIR="$PROJECT_DIR/Assets/Settings/Build Profiles"
LOG_FILE="$PROJECT_DIR/Logs/build-webgl.log"
BUILD_METHOD="Codewrx.TestProject.Editor.WebGLPlayerBuild.Build"

if ! ls "$PROFILE_DIR"/*.asset >/dev/null 2>&1; then
  echo "[build-webgl] Creating the WebGL build profile"
  "$UNITY_CLI" build "$PROJECT_DIR" --create-profile WebGL --no-tail
fi

mkdir -p "$OUTPUT_DIR"
echo "[build-webgl] Building the development WebGL player into $OUTPUT_DIR (log: $LOG_FILE)"
START_SECONDS=$SECONDS
set +e
"$UNITY_CLI" build "$PROJECT_DIR" \
  --execute-method "$BUILD_METHOD" \
  --output "$OUTPUT_DIR" \
  --log-file "$LOG_FILE" \
  --allow-dirty-build \
  --no-provenance \
  --no-tail \
  --target WebGL
CLI_EXIT=$?
set -e

if [ "$CLI_EXIT" -ne 0 ] || ! grep -q "\[WebGLPlayerBuild\] Result Succeeded" "$LOG_FILE"; then
  echo "[build-webgl] FAILED (exit $CLI_EXIT). Errors from $LOG_FILE:" >&2
  grep -E "error CS|Error|\[WebGLPlayerBuild\]|emcc|wasm-ld|undefined symbol" "$LOG_FILE" | grep -v "^Refreshing" | head -40 >&2 || true
  exit 1
fi

grep "\[WebGLPlayerBuild\] Result" "$LOG_FILE"
echo "[build-webgl] Succeeded in $((SECONDS - START_SECONDS)) s: $(du -sh "$OUTPUT_DIR" | cut -f1) in $OUTPUT_DIR"
