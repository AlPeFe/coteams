#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

CRISPASR_VERSION="v0.8.61"
BACKEND="auto"   # auto | cpu | avx512 | vulkan
MODEL="cohere"   # cohere | parakeet
QUANT=""         # cohere: q5_k (default) | q8_0 | q4_k  |  parakeet: q8_0 (default) | q5_0 | q4_k
SKIP_MODEL=0
DRY_RUN=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --backend) BACKEND="$2"; shift 2 ;;
    --model) MODEL="$2"; shift 2 ;;
    --quant) QUANT="$2"; shift 2 ;;
    --skip-model) SKIP_MODEL=1; shift ;;
    --dry-run) DRY_RUN=1; shift ;;
    *) echo "Uso: $0 [--backend auto|cpu|avx512|vulkan] [--model cohere|parakeet] [--quant q5_k|q8_0|q4_k|q5_0] [--skip-model] [--dry-run]"; exit 1 ;;
  esac
done

ARCH="$(uname -m)"
if [[ "$ARCH" != "x86_64" && "$ARCH" != "aarch64" ]]; then
  echo "Arquitectura no soportada automáticamente: $ARCH" >&2
  exit 1
fi

if [[ "$ARCH" == "aarch64" ]]; then
  ASSET="crispasr-linux-arm64.tar.gz"
elif [[ "$BACKEND" == "vulkan" ]]; then
  ASSET="crispasr-linux-x86_64-vulkan.tar.gz"
elif [[ "$BACKEND" == "avx512" ]]; then
  ASSET="crispasr-linux-x86_64-avx512.tar.gz"
elif [[ "$BACKEND" == "auto" ]] && grep -q "avx512f" /proc/cpuinfo 2>/dev/null; then
  ASSET="crispasr-linux-x86_64-avx512.tar.gz"
else
  ASSET="crispasr-linux-x86_64.tar.gz"
fi

CRISPASR_URL="https://github.com/CrispStrobe/CrispASR/releases/download/${CRISPASR_VERSION}/${ASSET}"
if [[ "$MODEL" == "parakeet" ]]; then
  QUANT="${QUANT:-q8_0}"
  MODEL_FILE="parakeet-tdt-0.6b-v3-${QUANT}.gguf"
  MODEL_URL="https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/${MODEL_FILE}"
else
  QUANT="${QUANT:-q5_k}"
  MODEL_FILE="cohere-transcribe-2-nano-${QUANT}.gguf"
  MODEL_URL="https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF/resolve/main/${MODEL_FILE}"
fi
SILERO_URL="https://github.com/snakers4/silero-vad/raw/master/src/silero_vad/data/silero_vad.onnx"

DOTNET_BIN=""
if command -v dotnet >/dev/null 2>&1; then
  DOTNET_BIN="$(command -v dotnet)"
elif [[ -x "${HOME}/.dotnet/dotnet" ]]; then
  DOTNET_BIN="${HOME}/.dotnet/dotnet"
  export DOTNET_ROOT="${DOTNET_ROOT:-${HOME}/.dotnet}"
  export PATH="${HOME}/.dotnet:${PATH}"
fi

echo "==> Coteams setup (Linux · .NET C#)"
echo "    CrispASR asset : $ASSET"
echo "    Modelo STT     : $MODEL_FILE"
echo "    .NET SDK       : ${DOTNET_BIN:-no encontrado (requiere .NET 10 SDK)}"

if [[ "$DRY_RUN" -eq 1 ]]; then
  echo "[dry-run] CrispASR URL: $CRISPASR_URL"
  echo "[dry-run] Model URL   : $MODEL_URL"
  echo "[dry-run] Silero URL  : $SILERO_URL"
  echo "[dry-run] Build cmd   : ${DOTNET_BIN:-dotnet} publish src/Coteams/Coteams.csproj -c Release -o publish"
  exit 0
fi

if [[ -z "$DOTNET_BIN" ]]; then
  echo "ERROR: No se encontró 'dotnet' SDK en PATH ni en ~/.dotnet/dotnet." >&2
  echo "Instala .NET 10 SDK con: curl -sSL https://dot.net/v1/dotnet-install.sh | bash /dev/stdin --channel 10.0" >&2
  exit 1
fi

mkdir -p bin models data exports

# 1) Descargar CrispASR
if [[ ! -x "bin/crispasr" ]]; then
  echo "==> Descargando CrispASR ($ASSET)..."
  TMP_TAR="$(mktemp /tmp/crispasr-XXXXXX.tar.gz)"
  curl -fL --progress-bar "$CRISPASR_URL" -o "$TMP_TAR"
  TMP_DIR="$(mktemp -d /tmp/crispasr-extract-XXXXXX)"
  tar -xzf "$TMP_TAR" -C "$TMP_DIR"
  find "$TMP_DIR" -maxdepth 3 \( -name "crispasr" -o -name "*.so*" \) -exec cp -a {} bin/ \;
  chmod +x bin/crispasr
  rm -rf "$TMP_TAR" "$TMP_DIR"
else
  echo "==> bin/crispasr ya existe, omitiendo descarga."
fi

# 2) Descargar Cohere Transcribe 2 Nano GGUF + Silero VAD ONNX
if [[ "$SKIP_MODEL" -eq 0 ]]; then
  if [[ ! -f "models/${MODEL_FILE}" ]]; then
    echo "==> Descargando ${MODEL_FILE}..."
    curl -fL --progress-bar "$MODEL_URL" -o "models/${MODEL_FILE}.part"
    mv "models/${MODEL_FILE}.part" "models/${MODEL_FILE}"
  else
    echo "==> models/${MODEL_FILE} ya existe."
  fi

  if [[ ! -f "models/silero_vad.onnx" ]]; then
    echo "==> Descargando silero_vad.onnx (opcional, mejora corte de pausas)..."
    curl -fL --silent --show-error "$SILERO_URL" -o "models/silero_vad.onnx" || \
      echo "    Aviso: no se pudo bajar silero_vad.onnx; se usará el VAD energético integrado."
  fi
fi

# 3) Compilar y publicar Coteams (.NET C#)
echo "==> Compilando Coteams (.NET C#)..."
"$DOTNET_BIN" publish src/Coteams/Coteams.csproj -c Release -o publish

# 4) Crear .env inicial si no existe
if [[ ! -f ".env" ]]; then
  cp .env.example .env
  sed -i "s|^TEAMS_PROCESS_NAME=.*|TEAMS_PROCESS_NAME=auto|" .env
  sed -i "s|^CRISPASR_MODEL_PATH=.*|CRISPASR_MODEL_PATH=./models/${MODEL_FILE}|" .env
  sed -i "s|^STT_MODEL=.*|STT_MODEL=${MODEL_FILE}|" .env
  echo "==> Creado .env a partir de .env.example. Edita LLM_BASE_URL, LLM_API_KEY y LLM_MODEL."
fi

# 5) Comprobar herramientas de audio Linux
if ! command -v pw-record >/dev/null 2>&1 && ! command -v pactl >/dev/null 2>&1; then
  echo "AVISO: instala 'pipewire-utils' o 'pulseaudio-utils' para captura por proceso en Linux."
fi

echo "==> Listo. Arranca con: ./scripts/start.sh"
