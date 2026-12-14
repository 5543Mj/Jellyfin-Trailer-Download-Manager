#!/usr/bin/env bash
set -Eeuo pipefail

APP_DIR="$(cd "$(dirname "$0")" && pwd)"
CONFIG_FILE="$APP_DIR/config.json"
EXAMPLE_FILE="$APP_DIR/config.example.json"
VENV_DIR="$APP_DIR/.venv"
DENO_INSTALL="$APP_DIR/.deno"
export DENO_INSTALL
export DENO_DIR="$DENO_INSTALL/cache"
export XDG_CACHE_HOME="$APP_DIR/.cache"
export PIP_CACHE_DIR="$APP_DIR/.cache/pip"

echo "Jellyfin Trailer Download Manager - Linux setup"
echo "Package directory: $APP_DIR"
echo

if [[ ! -f "$APP_DIR/trailer_manager.py" ]]; then
    echo "ERROR: trailer_manager.py is missing from $APP_DIR"
    exit 1
fi

if [[ ! -f "$EXAMPLE_FILE" ]]; then
    echo "ERROR: config.example.json is missing from $APP_DIR"
    exit 1
fi

PYTHON_BIN=""
for candidate in python3.13 python3.12 python3.11 python3; do
    if command -v "$candidate" >/dev/null 2>&1; then
        if "$candidate" -c 'import sys; raise SystemExit(0 if sys.version_info >= (3, 11) else 1)' >/dev/null 2>&1; then
            PYTHON_BIN="$(command -v "$candidate")"
            break
        fi
    fi
done

if [[ -z "$PYTHON_BIN" ]]; then
    echo "ERROR: Python 3.11 or newer was not found."
    echo "On Debian/Ubuntu, try: sudo apt-get update && sudo apt-get install -y python3 python3-venv"
    exit 1
fi

echo "Using Python: $PYTHON_BIN"
if ! "$PYTHON_BIN" -m venv "$VENV_DIR"; then
    echo
    echo "ERROR: Could not create the virtual environment."
    echo "On Debian/Ubuntu, install the venv package, then run this installer again:"
    echo "  sudo apt-get install -y python3-venv"
    exit 1
fi

echo
echo "Installing yt-dlp and its recommended Python components..."
"$VENV_DIR/bin/python" -m pip install --upgrade pip
"$VENV_DIR/bin/python" -m pip install --upgrade -r "$APP_DIR/requirements.txt"

if [[ ! -f "$CONFIG_FILE" ]]; then
    cp "$EXAMPLE_FILE" "$CONFIG_FILE"
    echo
    echo "Created config.json from config.example.json."
    echo "Complete your Jellyfin and TMDb details in the Trailer Manager plugin settings page."
else
    echo
    echo "Existing config.json found; it will be preserved."
fi

"$VENV_DIR/bin/python" - "$CONFIG_FILE" "$VENV_DIR/bin/yt-dlp" <<'PY'
import json
import shutil
import sys
from pathlib import Path

config_path = Path(sys.argv[1])
yt_dlp_path = str(Path(sys.argv[2]).resolve())

with config_path.open("r", encoding="utf-8") as stream:
    config = json.load(stream)

# Point the downloader to the yt-dlp installed in this package's private venv.
config["yt_dlp_path"] = yt_dlp_path

# Fill ffmpeg_path only when the user has not already configured it.
if not config.get("ffmpeg_path"):
    config["ffmpeg_path"] = shutil.which("ffmpeg") or ""

with config_path.open("w", encoding="utf-8") as stream:
    json.dump(config, stream, indent=2, ensure_ascii=False)
    stream.write("\n")
PY

echo
echo "yt-dlp version:"
"$VENV_DIR/bin/yt-dlp" --version

echo
if command -v ffmpeg >/dev/null 2>&1 && command -v ffprobe >/dev/null 2>&1; then
    echo "FFmpeg and ffprobe: found"
else
    echo "WARNING: FFmpeg and/or ffprobe were not found."
    echo "They are needed when yt-dlp must merge separate audio and video streams."
    echo "On Debian/Ubuntu, install them with:"
    echo "  sudo apt-get update && sudo apt-get install -y ffmpeg"
fi

echo
if [[ -x "$DENO_INSTALL/bin/deno" ]]; then
    echo "JavaScript runtime: private Deno found ($("$DENO_INSTALL/bin/deno" --version | head -n 1))"
elif command -v deno >/dev/null 2>&1; then
    echo "JavaScript runtime: system Deno found ($(deno --version | head -n 1))"
elif command -v node >/dev/null 2>&1 && node -e 'process.exit(Number(process.versions.node.split(".")[0]) >= 22 ? 0 : 1)' >/dev/null 2>&1; then
    echo "JavaScript runtime: Node.js found ($(node --version))"
else
    echo "No supported JavaScript runtime found; installing Deno privately..."
    if ! command -v curl >/dev/null 2>&1; then
        echo "ERROR: curl is required to install the private Deno runtime."
        exit 1
    fi
    curl -fsSL https://deno.land/install.sh | sh -s -- -y
    if [[ ! -x "$DENO_INSTALL/bin/deno" ]]; then
        echo "ERROR: Deno installer completed without creating $DENO_INSTALL/bin/deno"
        exit 1
    fi
    echo "JavaScript runtime: private Deno installed ($("$DENO_INSTALL/bin/deno" --version | head -n 1))"
fi

echo
echo "Setup environment:"
echo "  Package directory: $APP_DIR"
echo "  Python executable: $VENV_DIR/bin/python"
echo "  Private Deno directory: $DENO_INSTALL"
echo "  Runtime cache directory: $APP_DIR/.cache"
echo
echo "Next:"
echo "  1. Open Jellyfin Dashboard > Plugins > Trailer Manager."
echo "  2. In Jellyfin / TMDb connection, confirm the server URL and library user ID, then enter both API keys."
echo "  3. In Downloader settings, refresh the library list, check the libraries to scan, and choose a writable trailer destination."
echo "  4. Leave Dry run / preview only enabled, save settings, and run a manual preview."
echo "  5. Review Recent activity and the Manual queue before turning off Dry run."
echo "No manual config.json editing is normally needed; the plugin settings page manages these values."
