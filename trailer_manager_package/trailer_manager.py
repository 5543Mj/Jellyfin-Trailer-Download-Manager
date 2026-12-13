#!/usr/bin/env python3
"""Collection-driven Jellyfin trailer downloader.

- Reads movie and Series root items from selected Jellyfin libraries.
- Uses existing TMDb provider IDs to find English YouTube trailers.
- Downloads one-file formats when available; otherwise merges separate audio/video streams.
- Resolution preference: 720p then 1080p.
- FFmpeg is used only to mux/merge streams with stream copy; no re-encoding.
- Saves trailers either in a central folder or beside their matching media item.
"""

from __future__ import annotations

import json
import logging
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone, timedelta
from pathlib import Path
from typing import Any
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode, quote, parse_qsl, quote_plus, urlsplit, urlunsplit
from urllib.request import Request, urlopen

SCRIPT_DIR = Path(__file__).resolve().parent
CONFIG_PATH = SCRIPT_DIR / "config.json"
STATE_PATH = SCRIPT_DIR / "trailer_manager_state.json"
LOG_PATH = SCRIPT_DIR / "trailer_manager.log"
REPORT_NAME = "Trailer Download Manual Queue.txt"
VIDEO_EXTENSIONS = {".webm", ".mp4", ".mkv", ".m4v", ".mov", ".avi", ".wmv", ".mpg", ".mpeg", ".ts", ".ogv"}
SUPPORTED_RESOLUTIONS = (480, 720, 1080, 1440)
DEFAULT_ENABLED_RESOLUTIONS = (1080, 720)
DOWNLOADER_VERSION = "0.5.4.0"

logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s | %(levelname)s | %(message)s",
    handlers=[logging.FileHandler(LOG_PATH, encoding="utf-8"), logging.StreamHandler(sys.stdout)],
)
log = logging.getLogger("TrailerManager")


class ManagerError(Exception):
    pass


def load_config() -> dict[str, Any]:
    if not CONFIG_PATH.exists():
        raise ManagerError(
            f"Missing {CONFIG_PATH.name}. Copy config.example.json to config.json and enter your API keys."
        )
    try:
        config = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as exc:
        raise ManagerError(f"Could not read config.json: {exc}") from exc

    required = ("jellyfin_url", "jellyfin_api_key", "jellyfin_user_id", "tmdb_api_key", "trailer_folder")
    missing = [key for key in required if not str(config.get(key, "")).strip() or "PASTE_" in str(config.get(key, ""))]
    if missing:
        raise ManagerError("Please fill in these config.json settings: " + ", ".join(missing))

    config.setdefault("movie_library_names", [])
    config.setdefault("tv_library_names", ["Cartoons", "Shows", "Series"])
    config.setdefault("include_tv_series", True)
    config.setdefault("max_download_attempts_per_run", 10)
    config.setdefault("seconds_between_downloads", 5)
    config.setdefault("no_english_retry_days", 30)
    config.setdefault("failed_retry_days", 7)
    config.setdefault("enabled_resolutions", list(DEFAULT_ENABLED_RESOLUTIONS))
    config.setdefault("yt_dlp_path", "yt-dlp")
    config.setdefault("ffmpeg_path", "/usr/bin/ffmpeg")
    config.setdefault("dry_run", False)
    config.setdefault("trailer_destination_mode", "central")
    destination_mode = str(config.get("trailer_destination_mode", "central")).strip().casefold()
    if destination_mode not in {"central", "alongside"}:
        raise ManagerError("trailer_destination_mode must be 'central' or 'alongside'.")
    config["trailer_destination_mode"] = destination_mode

    enabled_resolutions = config.get("enabled_resolutions", list(DEFAULT_ENABLED_RESOLUTIONS))
    if not isinstance(enabled_resolutions, list):
        raise ManagerError("enabled_resolutions must be a list of resolution heights.")
    try:
        parsed_resolutions = {int(height) for height in enabled_resolutions}
    except (TypeError, ValueError):
        raise ManagerError("enabled_resolutions contains an invalid resolution.")
    unsupported_resolutions = parsed_resolutions.difference(SUPPORTED_RESOLUTIONS)
    if unsupported_resolutions:
        raise ManagerError(
            "Unsupported resolution(s): " + ", ".join(str(value) for value in sorted(unsupported_resolutions))
        )
    enabled_resolutions = sorted(parsed_resolutions, reverse=True)
    if not enabled_resolutions:
        raise ManagerError("Enable at least one trailer resolution (480p, 720p, 1080p, or 2K/1440p).")
    config["enabled_resolutions"] = enabled_resolutions

    if "enabled_library_ids" in config:
        library_ids = config["enabled_library_ids"]
        if not isinstance(library_ids, list):
            raise ManagerError("enabled_library_ids must be a list of Jellyfin library IDs.")
        config["enabled_library_ids"] = sorted({
            str(value).strip() for value in library_ids
            if value is not None and str(value).strip()
        })

    return config


def redact_sensitive_url(url: str) -> str:
    """Mask API credentials in URLs before they can appear in logs or errors."""
    parts = urlsplit(url)
    query_items = parse_qsl(parts.query, keep_blank_values=True)
    redacted_items = [
        (key, "[REDACTED]" if key.casefold() in {"api_key", "apikey", "access_token"} else value)
        for key, value in query_items
    ]
    return urlunsplit((parts.scheme, parts.netloc, parts.path, urlencode(redacted_items), parts.fragment))


def http_json(url: str, headers: dict[str, str], timeout: int = 35) -> Any:
    request = Request(url, headers=headers, method="GET")
    try:
        with urlopen(request, timeout=timeout) as response:
            raw = response.read().decode("utf-8")
        return json.loads(raw)
    except HTTPError as exc:
        body = ""
        try:
            body = exc.read().decode("utf-8", errors="replace")[:500]
        except Exception:
            pass
        safe_url = redact_sensitive_url(url)
        for key, value in parse_qsl(urlsplit(url).query, keep_blank_values=True):
            if key.casefold() in {"api_key", "apikey", "access_token"} and value:
                body = body.replace(value, "[REDACTED]").replace(quote_plus(value), "[REDACTED]")
        raise ManagerError(f"HTTP {exc.code} from {safe_url}: {body}") from exc
    except (URLError, TimeoutError, json.JSONDecodeError) as exc:
        raise ManagerError(f"Request failed for {redact_sensitive_url(url)}: {exc}") from exc


def jellyfin_headers(api_key: str) -> dict[str, str]:
    # Jellyfin 10.11+ expects API keys in the Authorization MediaBrowser scheme.
    # X-Emby-Token is an older auth mechanism and may be disabled/rejected.
    return {
        "Authorization": f'MediaBrowser Token="{api_key}"',
        "Accept": "application/json",
    }


def get_jellyfin_user_id(config: dict[str, Any]) -> str:
    # Dashboard-created API keys are server-level and are not owned by a user.
    # Therefore /Users/Me returns HTTP 400. Supply the user ID explicitly.
    user_id = str(config.get("jellyfin_user_id", "")).strip()
    if not user_id:
        raise ManagerError(
            "Missing jellyfin_user_id in config.json. Copy the user's ID from "
            "Jellyfin Dashboard/browser diagnostics and add it to the config."
        )
    return user_id


def get_views(base_url: str, user_id: str, headers: dict[str, str]) -> list[dict[str, Any]]:
    url = f"{base_url.rstrip('/')}/Users/{quote(user_id)}/Views"
    data = http_json(url, headers)
    return data.get("Items", [])


def get_library_items(
    base_url: str,
    user_id: str,
    library_id: str,
    item_type: str,
    headers: dict[str, str],
) -> list[dict[str, Any]]:
    results: list[dict[str, Any]] = []
    start = 0
    page_size = 500
    while True:
        query = urlencode({
            "ParentId": library_id,
            "UserId": user_id,
            "Recursive": "true",
            "IncludeItemTypes": item_type,
            "Fields": "ProviderIds,ProductionYear,Path",
            "StartIndex": start,
            "Limit": page_size,
        })
        data = http_json(f"{base_url.rstrip('/')}/Items?{query}", headers)
        batch = data.get("Items", [])
        results.extend(batch)
        total = int(data.get("TotalRecordCount", len(results)))
        if not batch or len(results) >= total:
            break
        start += len(batch)
    return results


def provider_tmdb_id(item: dict[str, Any]) -> str | None:
    provider_ids = item.get("ProviderIds") or {}
    for key, value in provider_ids.items():
        if key.casefold() in {"tmdb", "themoviedb"} and str(value).strip():
            return str(value).strip()
    return None


def normalize_title(value: str) -> str:
    value = re.sub(r"\s*\(\d{4}\)\s*$", "", value.strip())
    return re.sub(r"[^a-z0-9]+", "", value.casefold())


def source_stem(item: dict[str, Any]) -> str:
    """Prefer the actual media filename stem; fall back to Jellyfin's title."""
    raw_path = str(item.get("Path") or "")
    if raw_path:
        path = Path(raw_path)
        if path.suffix.casefold() in VIDEO_EXTENSIONS:
            return path.stem.strip()
    return str(item.get("Name") or "Untitled").strip()


def clean_filename(name: str) -> str:
    name = re.sub(r'[\\/:*?"<>|\x00-\x1f]', " - ", name)
    name = re.sub(r"\s+", " ", name).strip().rstrip(".")
    return name or "Untitled"


def item_year(item: dict[str, Any]) -> str | None:
    year = item.get("ProductionYear")
    if year:
        return str(year)
    date = item.get("PremiereDate") or item.get("ProductionYear")
    if isinstance(date, str) and len(date) >= 4 and date[:4].isdigit():
        return date[:4]
    return None


def build_targets(config: dict[str, Any], base_url: str, user_id: str, headers: dict[str, str]) -> list[dict[str, Any]]:
    has_library_selection = "enabled_library_ids" in config
    enabled_library_ids = {
        str(value).strip().casefold() for value in config.get("enabled_library_ids", [])
        if str(value).strip()
    }
    if has_library_selection and not enabled_library_ids:
        raise ManagerError(
            "No Jellyfin libraries are enabled for scanning. Check at least one library in the Trailer Manager settings."
        )

    views = get_views(base_url, user_id, headers)
    movie_names = {str(x).casefold() for x in config.get("movie_library_names", []) if str(x).strip()}
    tv_names = {str(x).casefold() for x in config.get("tv_library_names", []) if str(x).strip()}
    targets: list[dict[str, Any]] = []
    seen_ids: set[tuple[str, str]] = set()
    matched_selected_libraries = 0
    selected_library_labels: list[str] = []
    found_selected_ids: set[str] = set()

    for library in views:
        collection_type = str(library.get("CollectionType") or "").casefold()
        library_name = str(library.get("Name") or "")
        library_id = str(library.get("Id") or "")
        if not library_id:
            continue

        item_type: str | None = None
        media_kind: str | None = None
        if has_library_selection:
            normalized_library_id = library_id.casefold()
            if normalized_library_id not in enabled_library_ids:
                continue
            if collection_type == "movies":
                item_type, media_kind = "Movie", "Movie"
            elif collection_type == "tvshows":
                item_type, media_kind = "Series", "TV Series"
            else:
                continue
            matched_selected_libraries += 1
            found_selected_ids.add(normalized_library_id)
            selected_library_labels.append(f"{media_kind}: {library_name}")
        elif collection_type == "movies" and (not movie_names or library_name.casefold() in movie_names):
            item_type, media_kind = "Movie", "Movie"
        elif config.get("include_tv_series", True) and collection_type == "tvshows" and library_name.casefold() in tv_names:
            # Include Series roots only. This deliberately excludes seasons and episodes.
            item_type, media_kind = "Series", "TV Series"
        if not item_type:
            continue

        for item in get_library_items(base_url, user_id, library_id, item_type, headers):
            item_id = str(item.get("Id") or "")
            if not item_id or (media_kind, item_id) in seen_ids:
                continue
            seen_ids.add((media_kind, item_id))
            title = source_stem(item)
            targets.append({
                "id": item_id,
                "type": media_kind,
                "library": library_name,
                "title": title,
                "jellyfin_name": str(item.get("Name") or title),
                "path": str(item.get("Path") or ""),
                "year": item_year(item),
                "tmdb_id": provider_tmdb_id(item),
            })

    if has_library_selection and matched_selected_libraries == 0:
        raise ManagerError(
            "None of the selected Jellyfin libraries were found for this user. Refresh the library list and save the selection again."
        )

    if has_library_selection:
        missing_ids = enabled_library_ids.difference(found_selected_ids)
        log.info(
            "Library selection: dashboard checkboxes (%d ID(s)); selected libraries: %s",
            len(enabled_library_ids),
            "; ".join(selected_library_labels) if selected_library_labels else "(none)",
        )
        if missing_ids:
            log.warning(
                "%d saved library ID(s) were not visible to this Jellyfin user. Refresh the library list and save again.",
                len(missing_ids),
            )
    else:
        legacy_selection = []
        for library in views:
            kind = str(library.get("CollectionType") or "").casefold()
            name = str(library.get("Name") or "")
            if kind == "movies" and (not movie_names or name.casefold() in movie_names):
                legacy_selection.append("Movie: " + name)
            elif kind == "tvshows" and config.get("include_tv_series", True) and name.casefold() in tv_names:
                legacy_selection.append("TV Series: " + name)
        log.info(
            "Library selection: legacy config.json name filters; selected libraries: %s",
            "; ".join(legacy_selection) if legacy_selection else "(none)",
        )

    # Add a year only when two items would otherwise write to the same filename.
    counts: dict[str, int] = {}
    for target in targets:
        key = normalize_title(target["title"])
        counts[key] = counts.get(key, 0) + 1
    for target in targets:
        stem = target["title"]
        if counts.get(normalize_title(stem), 0) > 1 and target.get("year"):
            if not re.search(r"\(\d{4}\)\s*$", stem):
                stem = f"{stem} ({target['year']})"
        target["output_stem"] = clean_filename(stem)

    return targets


def existing_stems(folder: Path, trailer_only: bool = False) -> set[str]:
    found: set[str] = set()
    for path in folder.iterdir():
        if path.name.startswith("._") or path.name.startswith(".") or not path.is_file():
            continue
        if path.suffix.casefold() not in VIDEO_EXTENSIONS:
            continue

        stem = path.stem
        trailer_suffix = next(
            (suffix for suffix in (".trailer", "-trailer", "_trailer") if stem.casefold().endswith(suffix)),
            None,
        )
        if trailer_only and not trailer_suffix:
            continue
        if trailer_suffix:
            stem = stem[:-len(trailer_suffix)]

        found.add(stem.casefold())
        # Also index a yearless form so "Title (2011).webm" prevents
        # a second copy being downloaded for "Title.mp4".
        found.add(normalize_title(stem))
    return found


def destination_for_target(
    target: dict[str, Any],
    destination_mode: str,
    central_folder: Path,
) -> tuple[Path, str]:
    """Return the destination folder and output stem for a specific Jellyfin item."""
    if destination_mode == "central":
        destination = central_folder
        output_stem = target["output_stem"]
    else:
        raw_path = str(target.get("path") or "").strip()
        if not raw_path:
            raise ManagerError("Jellyfin did not provide a media path for this item.")

        media_path = Path(raw_path).expanduser()
        if target["type"] == "Movie":
            destination = media_path.parent
        elif media_path.is_dir():
            # Jellyfin's Series Path is normally the series folder itself.
            destination = media_path
        else:
            # Be tolerant of servers that return a file path for the Series item.
            destination = media_path.parent
        output_stem = target["output_stem"] + ".trailer"

    if not destination.is_dir():
        raise ManagerError(f"Media destination folder does not exist or is inaccessible: {destination}")
    if not os.access(destination, os.W_OK | os.X_OK):
        raise ManagerError(f"The jellyfin account cannot write to the trailer destination folder: {destination}")
    return destination, output_stem


def output_already_exists(target: dict[str, Any], found: set[str]) -> bool:
    stems = {target["output_stem"].casefold(), target["title"].casefold(), target["jellyfin_name"].casefold()}
    year = target.get("year")
    if year:
        stems.add(f"{target['title']} ({year})".casefold())
        stems.add(f"{target['jellyfin_name']} ({year})".casefold())
    return any(stem in found or normalize_title(stem) in found for stem in stems)


def tmdb_videos(api_key: str, media_type: str, tmdb_id: str) -> list[dict[str, Any]]:
    url = f"https://api.themoviedb.org/3/{media_type}/{quote(tmdb_id)}/videos?" + urlencode({
        "api_key": api_key,
        "language": "en-US",
    })
    data = http_json(url, {"Accept": "application/json"})
    videos = data.get("results", [])
    # Strict English only, YouTube only, and trailer type only.
    english = [
        video for video in videos
        if str(video.get("iso_639_1") or "").casefold() == "en"
        and str(video.get("site") or "").casefold() == "youtube"
        and str(video.get("type") or "").casefold() == "trailer"
        and str(video.get("key") or "").strip()
    ]
    # Prefer official uploads, then newer published trailers.
    english.sort(
        key=lambda video: (
            bool(video.get("official")),
            str(video.get("published_at") or ""),
        ),
        reverse=True,
    )
    return english


def yt_dlp_executable(config: dict[str, Any]) -> str:
    value = os.path.expanduser(str(config.get("yt_dlp_path", "yt-dlp")))
    resolved = shutil.which(value) if not Path(value).is_absolute() else value
    if not resolved or not Path(resolved).exists():
        raise ManagerError(
            "Could not find yt-dlp. Set yt_dlp_path in config.json to its full path, "
            "for example /home/macington/trailer-manager-venv/bin/yt-dlp."
        )
    return resolved


def run_ytdlp_json(executable: str, url: str) -> dict[str, Any]:
    command = [
        executable, "--dump-single-json", "--skip-download", "--no-warnings",
        "--no-playlist", "--no-colors", url,
    ]
    result = subprocess.run(command, capture_output=True, text=True, timeout=180)
    if result.returncode != 0 or not result.stdout.strip():
        detail = (result.stderr or result.stdout or "yt-dlp returned no video information").strip()
        raise ManagerError(detail[-1200:])
    try:
        return json.loads(result.stdout)
    except json.JSONDecodeError as exc:
        raise ManagerError("yt-dlp returned invalid format information.") from exc


def _has_stream(fmt: dict[str, Any], stream: str) -> bool:
    codec = str(fmt.get(f"{stream}codec") or "none").casefold()
    return codec != "none"


def _format_language_allowed(fmt: dict[str, Any]) -> bool:
    # TMDb has already identified the selected trailer as English. YouTube often
    # omits a language tag on its only audio stream; accept absent tags, but reject
    # an explicitly non-English audio stream.
    language = str(fmt.get("language") or "").strip().casefold()
    return not language or language == "en" or language.startswith("en-")


def _best_by_bitrate(formats: list[dict[str, Any]], bitrate_keys: tuple[str, ...]) -> dict[str, Any] | None:
    if not formats:
        return None
    def score(fmt: dict[str, Any]) -> float:
        for key in bitrate_keys:
            try:
                value = float(fmt.get(key) or 0)
                if value:
                    return value
            except (TypeError, ValueError):
                pass
        return 0.0
    return max(formats, key=score)


def choose_download_format(
    info: dict[str, Any],
    enabled_resolutions: list[int] | tuple[int, ...] | None = None,
) -> dict[str, Any] | None:
    """Choose the highest available enabled resolution, then fall back lower.

    At each height, prefer WebM, then MP4. Separate streams are returned as a
    format selector for yt-dlp to merge.
    """
    formats = [f for f in (info.get("formats") or []) if f.get("has_drm") is not True]
    resolutions = sorted(
        set(enabled_resolutions or DEFAULT_ENABLED_RESOLUTIONS).intersection(SUPPORTED_RESOLUTIONS),
        reverse=True,
    )

    for wanted_height in resolutions:
        for container in ("webm", "mp4"):
            # Avoid FFmpeg entirely when a single file already contains both streams.
            direct = [
                f for f in formats
                if f.get("height") == wanted_height
                and str(f.get("ext") or "").casefold() == container
                and _has_stream(f, "v") and _has_stream(f, "a")
            ]
            chosen = _best_by_bitrate(direct, ("tbr", "vbr"))
            if chosen:
                return {
                    "kind": "single",
                    "format_id": str(chosen["format_id"]),
                    "ext": container,
                    "height": wanted_height,
                }

            # For WebM, pair WebM video with WebM audio (normally Opus/Vorbis).
            # For MP4, pair MP4 video with M4A/MP4 audio (normally AAC).
            video_formats = [
                f for f in formats
                if f.get("height") == wanted_height
                and str(f.get("ext") or "").casefold() == container
                and _has_stream(f, "v") and not _has_stream(f, "a")
            ]
            audio_exts = {"webm"} if container == "webm" else {"m4a", "mp4"}
            audio_formats = [
                f for f in formats
                if str(f.get("ext") or "").casefold() in audio_exts
                and not _has_stream(f, "v") and _has_stream(f, "a")
                and _format_language_allowed(f)
            ]
            best_video = _best_by_bitrate(video_formats, ("tbr", "vbr"))
            best_audio = _best_by_bitrate(audio_formats, ("abr", "tbr"))
            if best_video and best_audio:
                return {
                    "kind": "merge",
                    "format_id": f'{best_video["format_id"]}+{best_audio["format_id"]}',
                    "ext": container,
                    "height": wanted_height,
                    "video_format_id": str(best_video["format_id"]),
                    "audio_format_id": str(best_audio["format_id"]),
                }

    return None


def download_selected_format(
    executable: str,
    url: str,
    fmt: dict[str, Any],
    folder: Path,
    output_stem: str,
    ffmpeg_path: str | None = None,
) -> Path:
    # yt-dlp downloads to a temporary folder on the destination filesystem.
    # If kind=merge, FFmpeg muxes the two already-compressed streams with stream copy.
    # No audio or video re-encoding is requested or permitted by this script.
    if fmt.get("kind") == "merge" and not ffmpeg_path:
        ffmpeg_path = shutil.which("ffmpeg")
        if not ffmpeg_path:
            raise ManagerError("Separate audio/video streams were selected, but FFmpeg was not found. Install FFmpeg or set ffmpeg_path in config.json.")

    with tempfile.TemporaryDirectory(prefix=".trailer-tmp-", dir=folder) as temp_name:
        temp_dir = Path(temp_name)
        template = str(temp_dir / f"download.%(ext)s")
        command = [
            executable,
            "--no-warnings",
            "--no-progress",
            "--no-playlist",
            "--no-colors",
            "--no-continue",
            "--no-overwrites",
            "--no-embed-metadata",
            "--no-embed-thumbnail",
            "--no-write-subs",
            "--no-write-auto-subs",
            "--format", str(fmt["format_id"]),
        ]
        if fmt.get("kind") == "merge":
            command.extend(["--merge-output-format", str(fmt["ext"])])
            if ffmpeg_path:
                command.extend(["--ffmpeg-location", ffmpeg_path])
        command.extend(["--output", template, url])

        result = subprocess.run(command, capture_output=True, text=True, timeout=1200)
        if result.returncode != 0:
            detail = (result.stderr or result.stdout or "yt-dlp download failed").strip()
            raise ManagerError(detail[-1600:])

        downloaded = [p for p in temp_dir.iterdir() if p.is_file() and not p.name.endswith((".part", ".ytdl"))]
        if len(downloaded) != 1:
            raise ManagerError(f"Expected one completed file after download/merge, found {len(downloaded)}.")
        source = downloaded[0]
        if source.suffix.casefold() not in VIDEO_EXTENSIONS:
            raise ManagerError(f"Unexpected downloaded file extension: {source.suffix or '(none)'}")

        destination = folder / f"{output_stem}{source.suffix.casefold()}"
        if destination.exists():
            raise ManagerError(f"Destination already exists: {destination.name}")
        shutil.move(str(source), str(destination))
        return destination


def read_state() -> dict[str, Any]:
    if not STATE_PATH.exists():
        return {"items": {}}
    try:
        data = json.loads(STATE_PATH.read_text(encoding="utf-8"))
        if not isinstance(data.get("items"), dict):
            return {"items": {}}
        return data
    except (OSError, json.JSONDecodeError):
        log.warning("State file could not be read; starting a fresh retry cache.")
        return {"items": {}}


def save_state(state: dict[str, Any]) -> None:
    temp_path = STATE_PATH.with_suffix(".tmp")
    temp_path.write_text(json.dumps(state, indent=2, ensure_ascii=False), encoding="utf-8")
    temp_path.replace(STATE_PATH)


def cache_is_current(entry: dict[str, Any], retry_days: int) -> bool:
    if retry_days <= 0:
        return False
    try:
        checked = datetime.fromisoformat(entry["checked_at"])
        if checked.tzinfo is None:
            checked = checked.replace(tzinfo=timezone.utc)
        return datetime.now(timezone.utc) - checked < timedelta(days=retry_days)
    except (KeyError, ValueError, TypeError):
        return False


def write_manual_report(folder: Path, unresolved: list[dict[str, str]], summary: dict[str, int]) -> None:
    report = SCRIPT_DIR / REPORT_NAME
    now = datetime.now().astimezone().strftime("%Y-%m-%d %H:%M %Z")
    lines = [
        "JELLYFIN TRAILER DOWNLOAD — MANUAL QUEUE",
        f"Updated: {now}",
        "",
        "Items below were not downloaded because no English trailer was found or an error occurred.",
        "Items skipped because a trailer file already existed are intentionally omitted.",
        "",
        f"Downloaded this run: {summary['downloaded']}",
        f"Already had a trailer: {summary['existing']}",
        f"No English trailer / failures: {len(unresolved)}",
        "",
    ]
    if not unresolved:
        lines.append("Nothing currently needs manual attention.")
    else:
        for index, entry in enumerate(unresolved, 1):
            lines.extend([
                f"{index}. {entry['title']}",
                f"   Type: {entry['type']} | Library: {entry['library']}",
                f"   TMDb ID: {entry.get('tmdb_id', 'not available')}",
                f"   Reason: {entry['reason']}",
                "",
            ])
    report.write_text("\n".join(lines).rstrip() + "\n", encoding="utf-8")


def main() -> int:
    try:
        config = load_config()
        log.info("Trailer Manager downloader version %s", DOWNLOADER_VERSION)
        log.info("Downloader script: %s", Path(__file__).resolve())
        log.info("Downloader configuration: %s", CONFIG_PATH.resolve())
        trailer_folder = Path(os.path.expanduser(config["trailer_folder"])).resolve()
        destination_mode = str(config.get("trailer_destination_mode", "central")).strip().casefold()
        if destination_mode == "central":
            trailer_folder.mkdir(parents=True, exist_ok=True)
        executable = yt_dlp_executable(config)
        base_url = str(config["jellyfin_url"]).rstrip("/")
        jf_headers = jellyfin_headers(str(config["jellyfin_api_key"]).strip())
        user_id = get_jellyfin_user_id(config)
        targets = build_targets(config, base_url, user_id, jf_headers)
        movie_count = sum(1 for item in targets if item["type"] == "Movie")
        series_count = sum(1 for item in targets if item["type"] == "TV Series")
        log.info("Found %d movies and %d TV series to check.", movie_count, series_count)

        state = read_state()
        state_items: dict[str, Any] = state.setdefault("items", {})
        central_found_files = existing_stems(trailer_folder) if destination_mode == "central" else set()
        max_attempts = max(1, int(config.get("max_download_attempts_per_run", 3)))
        pause_seconds = max(0, int(config.get("seconds_between_downloads", 5)))
        no_english_days = max(0, int(config.get("no_english_retry_days", 30)))
        failed_days = max(0, int(config.get("failed_retry_days", 7)))
        enabled_resolutions = config["enabled_resolutions"]
        dry_run = bool(config.get("dry_run", False))

        summary = {"downloaded": 0, "existing": 0, "attempted": 0}
        unresolved: list[dict[str, str]] = []
        now_iso = datetime.now(timezone.utc).isoformat()

        for target in targets:
            key = f"{target['type']}:{target['id']}"
            title = target["title"]
            try:
                output_folder, destination_stem = destination_for_target(
                    target, destination_mode, trailer_folder
                )
                found_files = central_found_files if destination_mode == "central" else existing_stems(
                    output_folder, trailer_only=True
                )
            except Exception as exc:
                reason = f"Could not prepare trailer destination: {exc}"
                state_items[key] = {"status": "failed", "reason": reason, "checked_at": now_iso}
                unresolved.append({
                    "title": title,
                    "type": target["type"],
                    "library": target["library"],
                    "tmdb_id": target.get("tmdb_id") or "not available",
                    "reason": reason,
                })
                continue

            if output_already_exists(target, found_files):
                summary["existing"] += 1
                state_items.pop(key, None)
                continue

            reason_prefix = {
                "title": title,
                "type": target["type"],
                "library": target["library"],
                "tmdb_id": target.get("tmdb_id") or "not available",
            }

            cached = state_items.get(key)
            if cached:
                status = cached.get("status")
                retry_days = no_english_days if status == "no_english" else failed_days
                if cache_is_current(cached, retry_days):
                    unresolved.append({**reason_prefix, "reason": cached.get("reason", "Previously skipped; waiting for retry window.")})
                    continue

            if not target.get("tmdb_id"):
                reason = "Jellyfin item has no TMDb provider ID."
                state_items[key] = {"status": "failed", "reason": reason, "checked_at": now_iso}
                unresolved.append({**reason_prefix, "reason": reason})
                continue

            media_type = "movie" if target["type"] == "Movie" else "tv"
            try:
                videos = tmdb_videos(str(config["tmdb_api_key"]).strip(), media_type, target["tmdb_id"])
            except Exception as exc:
                reason = f"TMDb lookup failed: {exc}"
                state_items[key] = {"status": "failed", "reason": reason, "checked_at": now_iso}
                unresolved.append({**reason_prefix, "reason": reason})
                continue

            time.sleep(0.25)  # Keep TMDb requests polite.
            if not videos:
                reason = "No English YouTube trailer is listed by TMDb."
                state_items[key] = {"status": "no_english", "reason": reason, "checked_at": now_iso}
                unresolved.append({**reason_prefix, "reason": reason})
                continue

            video = videos[0]
            video_url = f"https://www.youtube.com/watch?v={video['key']}"
            summary["attempted"] += 1

            try:
                log.info("Checking formats for %s (%s).", title, video.get("name", "English trailer"))
                info = run_ytdlp_json(executable, video_url)
                fmt = choose_download_format(info, enabled_resolutions)
                if not fmt:
                    enabled_labels = ", ".join(f"{height}p" if height != 1440 else "2K (1440p)" for height in enabled_resolutions)
                    reason = f"No compatible English audio+video combination found at enabled resolutions ({enabled_labels}). No conversion was attempted."
                    state_items[key] = {"status": "failed", "reason": reason, "checked_at": now_iso}
                    unresolved.append({**reason_prefix, "reason": reason})
                else:
                    height = fmt.get("height")
                    ext = fmt.get("ext")
                    if fmt.get("kind") == "merge":
                        ffmpeg_path = os.path.expanduser(str(config.get("ffmpeg_path") or shutil.which("ffmpeg") or ""))
                        if not ffmpeg_path or not Path(ffmpeg_path).exists():
                            raise ManagerError("FFmpeg is required to merge separate streams but was not found. Set ffmpeg_path in config.json.")
                    else:
                        ffmpeg_path = None

                    format_label = {"webm": "WebM", "mp4": "MP4"}.get(str(ext).casefold(), str(ext).upper())
                    log.info("Selected %sp %s for %s.", height, format_label, title)

                    if dry_run:
                        log.info("DRY RUN: would download %s to %s.", title, output_folder / (destination_stem + "." + ext))
                    else:
                        destination = download_selected_format(executable, video_url, fmt, output_folder, destination_stem, ffmpeg_path)
                        log.info("Saved: %s", destination)
                        summary["downloaded"] += 1
                        saved_stem = destination.stem
                        trailer_suffix = next(
                            (suffix for suffix in (".trailer", "-trailer", "_trailer") if saved_stem.casefold().endswith(suffix)),
                            None,
                        )
                        if trailer_suffix:
                            saved_stem = saved_stem[:-len(trailer_suffix)]
                        found_files.add(saved_stem.casefold())
                        found_files.add(normalize_title(saved_stem))
                        state_items.pop(key, None)
            except Exception as exc:
                reason = f"Download failed: {exc}"
                state_items[key] = {"status": "failed", "reason": reason, "checked_at": now_iso}
                unresolved.append({**reason_prefix, "reason": reason})

            save_state(state)
            if summary["attempted"] >= max_attempts:
                break
            if pause_seconds:
                time.sleep(pause_seconds)

        save_state(state)
        write_manual_report(trailer_folder, unresolved, summary)
        log.info(
            "Finished. Downloaded %d; already present %d; attempted %d download(s). Manual queue: %s",
            summary["downloaded"], summary["existing"], summary["attempted"], SCRIPT_DIR / REPORT_NAME,
        )
        return 0

    except KeyboardInterrupt:
        log.warning("Stopped by user. Any incomplete download remains in a hidden temporary folder and will not be treated as a completed trailer.")
        return 130
    except Exception as exc:
        log.error("Stopped: %s", exc)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())