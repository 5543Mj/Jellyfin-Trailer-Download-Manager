# Companion Python downloader

This is the companion package used by the Jellyfin Trailer Download Manager plugin. The downloader can also be run manually from a terminal without the Jellyfin plugin.

## Requirements

- Python **3.11 or newer**
- yt-dlp installed in a Python virtual environment
- FFmpeg and ffprobe for merging separate audio/video streams (stream copy; no re-encoding)
- A supported JavaScript runtime for full YouTube support: Deno 2.3+ is recommended, or Node.js 22+

The downloader itself uses only the Python standard library. The `requirements.txt` file installs `yt-dlp[default]`, which includes yt-dlp and the Python-side EJS challenge-solver package.

yt-dlp's documentation explains its current dependencies:
- https://github.com/yt-dlp/yt-dlp#dependencies
- https://github.com/yt-dlp/yt-dlp/wiki/EJS

## Linux quick setup (Debian, Ubuntu, Raspberry Pi OS)

Run the installer as the same account that will run the downloader, or make sure that account has write access to this package directory and the configured trailer folder.

If Python 3.11+, FFmpeg, or ffprobe are missing on Debian/Ubuntu, install the system packages first:

```bash
sudo apt-get update
sudo apt-get install -y python3 python3-venv ffmpeg
```

Then run:

```bash
bash install-linux.sh
```

The installer:

1. Finds Python 3.11 or newer.
2. Creates a private `.venv` folder beside the downloader.
3. Installs or upgrades `yt-dlp[default]` into that environment.
4. Creates `config.json` from `config.example.json` only when no config already exists.
5. Updates only `yt_dlp_path` in the private config, and fills `ffmpeg_path` only if it was blank.
6. Checks for FFmpeg and ffprobe; uses Node.js 22+ if available, otherwise installs Deno privately inside the package. Deno and yt-dlp/Python caches are stored under the package directory.

The installer does **not** overwrite an existing `config.json` or remove logs, retry state, manual queue entries, or downloaded trailers. It does not install system packages automatically. When used by the Jellyfin plugin, uninstalling Trailer Manager removes this managed package and its private runtimes/caches, but leaves shared Python and FFmpeg system packages untouched.

### Running with Jellyfin

For a typical Linux Jellyfin installation, the package directory and trailer destination must be writable by the `jellyfin` account. Example:

```bash
sudo mkdir -p /opt/jellyfin-trailer-manager
sudo cp -a trailer_manager_package/. /opt/jellyfin-trailer-manager/
sudo chown -R jellyfin:jellyfin /opt/jellyfin-trailer-manager
sudo -u jellyfin bash /opt/jellyfin-trailer-manager/install-linux.sh
```

The installer will print the values to enter in the Jellyfin plugin dashboard:

- Package directory: `/opt/jellyfin-trailer-manager`
- Python executable: `/opt/jellyfin-trailer-manager/.venv/bin/python`

The same `jellyfin` account must be able to write to the configured `trailer_folder`.

## Configure config.json

After the installer creates the file, edit `config.json` and provide:

- `jellyfin_url`: Jellyfin server base URL, such as `http://127.0.0.1:8096` when the downloader runs on the Jellyfin host.
- `jellyfin_user_id`: Jellyfin user ID used to enumerate that user's library views.
- `jellyfin_api_key`: a Jellyfin API key.
- `tmdb_api_key`: a TMDb API key.
- `trailer_folder`: central folder where completed trailer files should be saved when central mode is selected.
- `trailer_destination_mode`: choose `central` (default) or `alongside`. Alongside mode puts each movie's trailer in the movie's folder and each series trailer in the series folder, named like `Movie Name (2020).trailer.mp4`. It uses Jellyfin's trailer-extra filename suffix and requires the `jellyfin` account to have write access to each media folder.
- `enabled_resolutions`: list of enabled video heights in pixels. Supported values are `480`, `720`, `1080`, and `1440` (2K). The downloader automatically tries the highest enabled resolution first, then falls back to lower enabled resolutions. The default `[1080, 720]` retains the normal HD options.

The example starts conservatively with TV scanning disabled. An empty `movie_library_names` list means all movie libraries are included. To scan TV series manually, set `include_tv_series` to true and list the exact series library names in `tv_library_names`. When the downloader is configured through the Jellyfin plugin, the dashboard detects Movies and TV Shows libraries and saves the chosen libraries as `enabled_library_ids`; this ID-based selection takes precedence over the legacy name lists.

The downloader processes one item at a time. `seconds_between_downloads` is a cooldown after each item that reaches the trailer format-check/download stage. It is not a parallel-download setting. The default for new configurations is 5 seconds; use `0` to disable the additional cooldown. Existing saved values are preserved during plugin updates.

Do not share or commit your live `config.json`. It contains API credentials. The repository ignores it.

## Run manually

From this directory:

```bash
.venv/bin/python trailer_manager.py
```

The first run should be a preview. Set `dry_run` to false only after confirming the selected libraries, output folder, and preview results.

## Current platform support

The included installer targets Linux systems, including Raspberry Pi OS ARM64 and Linux x86-64. Windows and macOS setup helpers are planned; users on those platforms can create a Python 3.11+ virtual environment and install dependencies with `python -m pip install -r requirements.txt`.

## Runtime files

The downloader stores its config, log, retry state, and manual queue beside `trailer_manager.py`. The downloaded trailers are stored in the separate `trailer_folder` configured by the user.


Set `no_english_retry_days` or `failed_retry_days` to `0` to retry those items on the next manual scan. Positive values defer the next retry until that many days have elapsed.
The downloader logs its version and the exact script/config paths it is using. It also prints a single summary of the libraries selected for the run, based on saved dashboard library IDs when present. This makes it straightforward to spot an old companion package that has not yet been updated.
