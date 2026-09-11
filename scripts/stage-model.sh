#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
MODEL_DIR="$ROOT/src/backend/models/jina-base-code"
DATA_DIR="${HOME}/.hell/models/jina-base-code"

mkdir -p "$MODEL_DIR"

for f in model.onnx tokenizer.json vocab.json merges.txt; do
  if [ -f "$MODEL_DIR/$f" ]; then
    continue
  fi
  if [ -f "$DATA_DIR/$f" ]; then
    cp "$DATA_DIR/$f" "$MODEL_DIR/$f"
    echo "staged $f from ~/.hell"
  else
    echo "missing $f (expected at $DATA_DIR/$f) — run the app once to auto-download, then re-run this script" >&2
  fi
done

echo "model dir: $(du -sh "$MODEL_DIR" 2>/dev/null || echo MISSING)"
