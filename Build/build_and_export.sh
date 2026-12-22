#!/usr/bin/env bash
# One-shot build + export: compiles with the app icon set in-process, overwrites the
# icon resources byte-for-byte from the reference exe, then packages the release.
set -e
ROOT="E:/projects/Starry Desk Pet"
UNITY="C:/Program Files/2022.3.62f3c1/Editor/Unity.exe"

# WeChat remote chat ships a pre-built DSH web-profile template with @xmanrui/dsh-im.
# Rebuild it with: python "$ROOT/Build/prepare_wechat_profile.py"
if [ ! -f "$ROOT/Assets/StreamingAssets/wechat-profile/web.zip" ]; then
  echo "wechat-profile template zip missing; run: python \"$ROOT/Build/prepare_wechat_profile.py\"" >&2
  exit 1
fi

echo "== build (icon applied in-process) =="
"$UNITY" -batchmode -quit -nographics -projectPath "$ROOT" \
  -executeMethod PetIconSetup.BuildWithIcon \
  -logFile "$ROOT/Build/build_export.log" > /dev/null 2>&1
if grep -q "error CS\|error :" "$ROOT/Build/build_export.log"; then
  grep -n "error CS\|error :" "$ROOT/Build/build_export.log" | head -20
  exit 1
fi
grep -n "PetIconSetup] build" "$ROOT/Build/build_export.log" 2>/dev/null || true

echo "== apply exact icon bytes =="
python "$ROOT/Build/apply_exe_icon.py" "$ROOT/Build/StarryDeskPet.exe"

echo "=== pack ==="
python "$ROOT/Build/pack_release.py"
