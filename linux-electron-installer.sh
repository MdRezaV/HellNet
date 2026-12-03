#!/usr/bin/env bash
#
# electron-installer.sh — Robust manual Electron binary installer
# Usage: ./electron-installer.sh [version]
#   No argument → reads version from node_modules/electron/package.json
#   With arg    → installs that specific version, e.g. ./electron-installer.sh 39.8.10
#
set -euo pipefail

# ── Colours ─────────────────────────────────────────────────────────
RED='\033[0;31m'; GRN='\033[0;32m'; YLW='\033[1;33m'; NC='\033[0m'
info()  { echo -e "${YLW}▸${NC} $*"; }
ok()    { echo -e "${GRN}✅${NC} $*"; }
die()   { echo -e "${RED}❌${NC} $*" >&2; exit 1; }

# ── Resolve project root (walk up until we find node_modules/electron)
ELECTRON_DIR=""
DIR="$(pwd)"
while [[ "$DIR" != "/" ]]; do
  if [[ -d "$DIR/node_modules/electron" ]]; then
    ELECTRON_DIR="$DIR/node_modules/electron"
    break
  fi
  DIR="$(dirname "$DIR")"
done
[[ -n "$ELECTRON_DIR" ]] || die "node_modules/electron not found (run pnpm install first)"

# ── Detect version ──────────────────────────────────────────────────
if [[ $# -ge 1 ]]; then
  VERSION="$1"
else
  VERSION=$(node -pe "require('${ELECTRON_DIR}/package.json').version" 2>/dev/null) \
    || die "Cannot read version from ${ELECTRON_DIR}/package.json"
fi
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+ ]] || die "Invalid version: $VERSION"

# ── Detect platform / arch ──────────────────────────────────────────
OS="$(uname -s | tr '[:upper:]' '[:lower:]')"
case "$OS" in
  linux)   PLATFORM="linux" ;;
  darwin)  PLATFORM="darwin" ;;
  msys*|mingw*|cygwin*) PLATFORM="win32" ;;
  *) die "Unsupported OS: $OS" ;;
esac

ARCH="$(uname -m)"
case "$ARCH" in
  x86_64|amd64)   ARCH="x64" ;;
  aarch64|arm64)  ARCH="arm64" ;;
  armv7l)         ARCH="armv7l" ;;
  i686|i386)      ARCH="ia32" ;;
  *) die "Unsupported arch: $ARCH" ;;
esac

ZIP_NAME="electron-v${VERSION}-${PLATFORM}-${ARCH}.zip"
TMP_ZIP="/tmp/${ZIP_NAME}"
BINARY_NAME="electron"
[[ "$PLATFORM" == "win32" ]] && BINARY_NAME="electron.exe"

info "Electron v${VERSION} (${PLATFORM}-${ARCH})"
info "Target: ${ELECTRON_DIR}/dist/"

# ── Clean previous install ──────────────────────────────────────────
rm -rf "${ELECTRON_DIR}/dist" "${ELECTRON_DIR}/path.txt"

# ── Download with mirror fallback ───────────────────────────────────
MIRRORS=(
  "https://cdn.npmmirror.com/binaries/electron/v${VERSION}/${ZIP_NAME}"
  "https://npmmirror.com/mirrors/electron/v${VERSION}/${ZIP_NAME}"
  "https://github.com/electron/electron/releases/download/v${VERSION}/${ZIP_NAME}"
)

download() {
  local url="$1" dest="$2"
  if command -v wget &>/dev/null; then
    wget -q --show-progress --timeout=30 --tries=2 -O "$dest" "$url"
  elif command -v curl &>/dev/null; then
    curl -fSL --connect-timeout 30 --retry 2 -o "$dest" "$url"
  else
    die "Neither wget nor curl found"
  fi
}

is_valid_zip() {
  [[ -f "$1" ]] && file "$1" 2>/dev/null | grep -qi 'zip archive'
}

if is_valid_zip "$TMP_ZIP"; then
  info "Using cached ${TMP_ZIP}"
else
  DOWNLOADED=false
  for URL in "${MIRRORS[@]}"; do
    info "Trying: ${URL}"
    rm -f "$TMP_ZIP"
    if download "$URL" "$TMP_ZIP" && is_valid_zip "$TMP_ZIP"; then
      DOWNLOADED=true
      break
    fi
    info "Failed or not a valid zip, trying next..."
  done
  [[ "$DOWNLOADED" == "true" ]] || die "All download mirrors failed"
fi

# ── Extract with fallback chain ─────────────────────────────────────
mkdir -p "${ELECTRON_DIR}/dist"
info "Extracting..."

extracted=false

# 1) unzip
if command -v unzip &>/dev/null; then
  if unzip -q -o "$TMP_ZIP" -d "${ELECTRON_DIR}/dist/" 2>/dev/null; then
    extracted=true
    info "Extracted with unzip"
  fi
fi

# 2) python3
if [[ "$extracted" == "false" ]] && command -v python3 &>/dev/null; then
  if python3 -c "
import zipfile, sys
with zipfile.ZipFile('${TMP_ZIP}') as z:
    z.extractall('${ELECTRON_DIR}/dist/')
" 2>/dev/null; then
    extracted=true
    info "Extracted with python3"
  fi
fi

# 3) 7z / 7za
if [[ "$extracted" == "false" ]]; then
  for CMD in 7z 7za; do
    if command -v "$CMD" &>/dev/null; then
      if "$CMD" x -o"${ELECTRON_DIR}/dist/" -y "$TMP_ZIP" >/dev/null 2>&1; then
        extracted=true
        info "Extracted with ${CMD}"
        break
      fi
    fi
  done
fi

# 4) busybox unzip
if [[ "$extracted" == "false" ]] && command -v busybox &>/dev/null; then
  if (cd "${ELECTRON_DIR}/dist" && busybox unzip "$TMP_ZIP") 2>/dev/null; then
    extracted=true
    info "Extracted with busybox"
  fi
fi

[[ "$extracted" == "true" ]] || die "No extraction tool succeeded"

# ── Post-install setup ──────────────────────────────────────────────
BIN_PATH="${ELECTRON_DIR}/dist/${BINARY_NAME}"

[[ -f "$BIN_PATH" ]] || die "Binary not found at ${BIN_PATH} after extraction"

printf '%s' "${BINARY_NAME}" > "${ELECTRON_DIR}/path.txt"
chmod +x "$BIN_PATH"
find "${ELECTRON_DIR}/dist" -name '*.so' -exec chmod +x {} + 2>/dev/null || true
find "${ELECTRON_DIR}/dist" -name '*.so.*' -exec chmod +x {} + 2>/dev/null || true

# ── Verify ──────────────────────────────────────────────────────────
INSTALLED_VER=$("$BIN_PATH" --version 2>/dev/null) || die "Binary exists but cannot execute"
ok "Electron ${INSTALLED_VER} installed successfully"