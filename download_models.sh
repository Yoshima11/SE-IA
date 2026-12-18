#!/usr/bin/env bash
set -euo pipefail

REPO="Yoshima11/SE-IA"
TAG="v1.0.0"
DEST="models/qwen2.5-1.5b"

FILES=(
  chat_template.jinja
  genai_config.json
  model.onnx
  model.onnx.data
  tokenizer.json
  tokenizer_config.json
)

BASE_URL="https://github.com/${REPO}/releases/download/${TAG}"

mkdir -p "$DEST"

echo "==> Descargando SHA256SUMS..."
curl -fL --retry 3 -o "${DEST}/SHA256SUMS" "${BASE_URL}/SHA256SUMS"

for f in "${FILES[@]}"; do
  url="${BASE_URL}/${f}"
  out="${DEST}/${f}"

  if [[ -f "$out" ]]; then
    expected=$(grep " ${f}$" "${DEST}/SHA256SUMS" | awk '{print $1}')
    actual=$(sha256sum "$out" | awk '{print $1}')
    if [[ "$expected" == "$actual" ]]; then
      echo "==> ${f} ya existe y coincide, saltando."
      continue
    else
      echo "==> ${f} existe pero no coincide, re-descargando..."
      rm -f "$out"
    fi
  fi

  echo "==> Descargando ${f}..."
  curl -fL --retry 3 -C - -o "$out" "$url"
done

echo "==> Verificando integridad..."
(cd "$DEST" && sha256sum -c SHA256SUMS)

echo "==> Listo. Modelo en ${DEST}/"
