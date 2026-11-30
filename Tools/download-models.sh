#!/usr/bin/env bash
# Baixa os modelos de pose da webcam (BlazePose/MediaPipe em ONNX, dos exemplos oficiais do Unity Inference Engine)
# e confere o SHA-256. Mesmo conteúdo do menu "Imitações ▸ Webcam ▸ Baixar modelos"; usado pelo GitHub Actions.
set -euo pipefail
cd "$(dirname "$0")/.."
DEST="Assets/_Imitacoes/Resources/Models/BlazePose"
BASE="https://raw.githubusercontent.com/Unity-Technologies/inference-engine-samples/main/BlazeDetectionSample/Pose/Assets/Models"
mkdir -p "$DEST"
while read -r file sha; do
  if [ -f "$DEST/$file" ] && echo "$sha  $DEST/$file" | sha256sum -c --status; then
    echo "ok        $file"; continue
  fi
  curl -fsSL --retry 3 -o "$DEST/$file.tmp" "$BASE/$file"
  echo "$sha  $DEST/$file.tmp" | sha256sum -c --status || { echo "SHA-256 não confere: $file" >&2; rm -f "$DEST/$file.tmp"; exit 1; }
  mv "$DEST/$file.tmp" "$DEST/$file"
  echo "baixado   $file"
done <<'LIST'
pose_detection.onnx 72081da8481170bc6d8fafa716455ee210b61a8cefed84c67fcbbf889a4c38cf
pose_landmarks_detector_full.onnx ae17ee8f076a5bbc28f65b939f46139c10f10c51ec4392a011e56d06d3f76c5d
pose_landmarks_detector_lite.onnx c9661bfb07f5baf0638cd67263d16b71d6512ae94908a069be0ade7f529b7248
LIST
