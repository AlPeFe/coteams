#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

NO_BROWSER="${NO_BROWSER:-0}"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-browser) NO_BROWSER=1; shift ;;
    start) shift ;;
    *) echo "Uso: $0 [--no-browser]" >&2; exit 1 ;;
  esac
done

if [[ -x "${HOME}/.dotnet/dotnet" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-${HOME}/.dotnet}"
  export PATH="${HOME}/.dotnet:${PATH}"
fi

if [[ -f ".env" ]]; then
  while IFS= read -r raw_line || [[ -n "$raw_line" ]]; do
    line="${raw_line#"${raw_line%%[![:space:]]*}"}"
    line="${line%"${line##*[![:space:]]}"}"
    [[ -z "$line" || "$line" == \#* ]] && continue
    line="${line#export }"
    [[ "$line" != *=* ]] && continue
    key="${line%%=*}"
    val="${line#*=}"
    key="${key%"${key##*[![:space:]]}"}"
    val="${val#"${val%%[![:space:]]*}"}"
    val="${val%"${val##*[![:space:]]}"}"
    if [[ "$val" == \"*\" && "$val" == *\" ]] || [[ "$val" == \'*\' && "$val" == *\' ]]; then
      val="${val:1:${#val}-2}"
    fi
    if [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] && [[ -z "${!key+x}" ]]; then
      export "${key}=${val}"
    fi
  done < ".env"
fi

APP_HOST="${APP_HOST:-127.0.0.1}"
APP_PORT="${APP_PORT:-8765}"
STT_URL="${STT_URL:-http://127.0.0.1:8081}"
CRISPASR_MODEL_PATH="${CRISPASR_MODEL_PATH:-./models/cohere-transcribe-2-nano-q5_k.gguf}"
CRISPASR_THREADS="${CRISPASR_THREADS:-4}"
STT_TRANSCRIPT_MODE="${STT_TRANSCRIPT_MODE:-clean}"
CRISPASR_LOG="${XDG_RUNTIME_DIR:-/tmp}/coteams-crispasr.log"

STT_PID=""
APP_PID=""
cleanup() {
  trap - EXIT INT TERM
  if [[ -n "$APP_PID" ]] && kill -0 "$APP_PID" 2>/dev/null; then
    kill "$APP_PID" 2>/dev/null || true
    wait "$APP_PID" 2>/dev/null || true
  fi
  if [[ -n "$STT_PID" ]] && kill -0 "$STT_PID" 2>/dev/null; then
    kill "$STT_PID" 2>/dev/null || true
    wait "$STT_PID" 2>/dev/null || true
  fi
}
trap cleanup EXIT INT TERM

# Arrancar CrispASR si existe binario + modelo y no está ya activo
if [[ -x "./bin/crispasr" && -f "$CRISPASR_MODEL_PATH" ]]; then
  if ! curl -fsS "${STT_URL}/health" >/dev/null 2>&1; then
    STT_PORT="${STT_URL##*:}"
    STT_PORT="${STT_PORT%%/*}"
    echo "==> Iniciando CrispASR local en puerto ${STT_PORT} (${CRISPASR_MODEL_PATH})..."
    export LD_LIBRARY_PATH="${ROOT_DIR}/bin:${LD_LIBRARY_PATH:-}"
    if [[ "$STT_TRANSCRIPT_MODE" == "clean" ]]; then
      export CRISPASR_COHERE_V2_CLEAN=1
    fi
    ./bin/crispasr --server -m "$CRISPASR_MODEL_PATH" --host 127.0.0.1 --port "$STT_PORT" -t "$CRISPASR_THREADS" >"$CRISPASR_LOG" 2>&1 &
    STT_PID=$!
    for _ in $(seq 1 30); do
      if curl -fsS "${STT_URL}/health" >/dev/null 2>&1; then
        echo "==> CrispASR listo."
        break
      fi
      sleep 0.5
    done
  else
    echo "==> CrispASR ya activo en ${STT_URL}."
  fi
else
  echo "==> Aviso: bin/crispasr o modelo no encontrado; el servidor arrancará sin STT local hasta ejecutar ./scripts/setup.sh"
fi

URL="http://${APP_HOST}:${APP_PORT}"

UI_PROFILE_DIR="${XDG_CACHE_HOME:-${HOME}/.cache}/coteams-ui"
mkdir -p "$UI_PROFILE_DIR"

open_ui_window() {
  if command -v chromium >/dev/null 2>&1; then
    chromium --user-data-dir="${UI_PROFILE_DIR}" --app="${URL}" --class=coteams --window-size=1120,760 >/dev/null 2>&1 &
  elif command -v google-chrome >/dev/null 2>&1; then
    google-chrome --user-data-dir="${UI_PROFILE_DIR}" --app="${URL}" --class=coteams --window-size=1120,760 >/dev/null 2>&1 &
  elif command -v brave-browser >/dev/null 2>&1; then
    brave-browser --user-data-dir="${UI_PROFILE_DIR}" --app="${URL}" --class=coteams --window-size=1120,760 >/dev/null 2>&1 &
  elif command -v xdg-open >/dev/null 2>&1; then
    xdg-open "${URL}" >/dev/null 2>&1 &
  fi
}

# Si Coteams ya está escuchando y sano en URL, abre solo la ventana sin duplicar el servidor
if curl -fsS "${URL}/" >/dev/null 2>&1 && curl -fsS "${URL}/api/status" >/dev/null 2>&1; then
  echo "==> Coteams ya está activo en ${URL}."
  if [[ "${NO_BROWSER}" != "1" ]]; then
    open_ui_window
  fi
  exit 0
fi

echo "==> Arrancando Coteams (.NET C#) en ${URL}"

# Abrir mini ventana en segundo plano cuando el servidor responda
if [[ "${NO_BROWSER}" != "1" ]]; then
  (
    for _ in $(seq 1 25); do
      if curl -fsS "${URL}/api/status" >/dev/null 2>&1; then
        open_ui_window
        break
      fi
      sleep 0.4
    done
  ) &
fi

export CRISPASR_AUTO_START=false
IDLE_ARGS=()
if [[ "${NO_BROWSER}" != "1" ]]; then
  IDLE_ARGS=(--exit-when-idle "${COTEAMS_IDLE_SHUTDOWN_SEC:-5}")
fi

if [[ -x "./publish/Coteams" ]]; then
  ./publish/Coteams serve --host "$APP_HOST" --port "$APP_PORT" "${IDLE_ARGS[@]}" &
elif [[ -f "./publish/Coteams.dll" ]]; then
  dotnet ./publish/Coteams.dll serve --host "$APP_HOST" --port "$APP_PORT" "${IDLE_ARGS[@]}" &
else
  dotnet run --project src/Coteams/Coteams.csproj -c Release -- serve --host "$APP_HOST" --port "$APP_PORT" "${IDLE_ARGS[@]}" &
fi
APP_PID=$!
wait "$APP_PID"
