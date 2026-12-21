#!/usr/bin/env bash
set -euo pipefail

DEST_DIR="$(dirname "$(readlink -f "$0")")/models/gguf"
MODEL_FILE="qwen2.5-3b-instruct-q4_k_m.gguf"
MODEL_URL="https://huggingface.co{MODEL_FILE}"

mkdir -p "$DEST_DIR"

if [ -f "$DEST_DIR/$MODEL_FILE" ]; then
    echo "El modelo ya existe en $DEST_DIR/$MODEL_FILE"
    exit 0
fi

echo "Descargando $MODEL_FILE en $DEST_DIR..."
curl -L -C - -o "$DEST_DIR/$MODEL_FILE" "$MODEL_URL"
echo "Descarga completada: $(ls -lh "$DEST_DIR/$MODEL_FILE")"
