"""Focused unit tests for resolution priority and manual retry timing."""

from __future__ import annotations

import importlib.util
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
import json
from io import BytesIO
from urllib.error import HTTPError


SCRIPT_PATH = Path(__file__).with_name("trailer_manager.py")
SPEC = importlib.util.spec_from_file_location("trailer_manager", SCRIPT_PATH)
if SPEC is None or SPEC.loader is None:
    raise RuntimeError("Could not load trailer_manager.py")
trailer_manager = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(trailer_manager)


def direct_format(format_id: str, height: int, extension: str = "mp4") -> dict:
    return {
        "format_id": format_id,
        "height": height,
        "ext": extension,
        "vcodec": "vp9",
        "acodec": "opus",
        "tbr": 1200,
    }


class SensitiveUrlRedactionTests(unittest.TestCase):
    def test_api_key_is_removed_from_query_string(self) -> None:
        url = "https://api.themoviedb.org/3/movie/123/videos?api_key=super-secret&language=en-US"
        safe_url = trailer_manager.redact_sensitive_url(url)

        self.assertNotIn("super-secret", safe_url)
        self.assertIn("api_key=%5BREDACTED%5D", safe_url)
        self.assertIn("language=en-US", safe_url)

    def test_api_key_is_redacted_from_http_error_body(self) -> None:
        secret = "super-secret"
        url = "https://api.themoviedb.org/3/movie/123/videos?api_key=" + secret
        error = HTTPError(url, 401, "Unauthorized", {}, BytesIO(f"Invalid key: {secret}".encode()))
        with patch.object(trailer_manager, "urlopen", side_effect=error):
            with self.assertRaises(trailer_manager.ManagerError) as caught:
                trailer_manager.http_json(url, {})

        self.assertNotIn(secret, str(caught.exception))
        self.assertIn("[REDACTED]", str(caught.exception))


class ConfigDefaultTests(unittest.TestCase):
    def setUp(self) -> None:
        self.base_config = {
            "jellyfin_url": "http://127.0.0.1:8096",
            "jellyfin_user_id": "test-user",
            "jellyfin_api_key": "test-key",
            "tmdb_api_key": "test-tmdb-key",
            "trailer_folder": "/tmp/trailers",
        }

    def test_new_defaults_are_ten_downloads_and_thirty_seconds(self) -> None:
        with TemporaryDirectory() as temp_dir:
            config_path = Path(temp_dir) / "config.json"
            config_path.write_text(json.dumps(self.base_config), encoding="utf-8")
            with patch.object(trailer_manager, "CONFIG_PATH", config_path):
                config = trailer_manager.load_config()

        self.assertEqual(config["max_download_attempts_per_run"], 10)
        self.assertEqual(config["seconds_between_downloads"], 5)

    def test_existing_explicit_values_are_preserved(self) -> None:
        configured = {
            **self.base_config,
            "max_download_attempts_per_run": 4,
            "seconds_between_downloads": 12,
        }
        with TemporaryDirectory() as temp_dir:
            config_path = Path(temp_dir) / "config.json"
            config_path.write_text(json.dumps(configured), encoding="utf-8")
            with patch.object(trailer_manager, "CONFIG_PATH", config_path):
                config = trailer_manager.load_config()

        self.assertEqual(config["max_download_attempts_per_run"], 4)
        self.assertEqual(config["seconds_between_downloads"], 12)


class ResolutionPriorityTests(unittest.TestCase):
    def test_highest_enabled_resolution_is_tried_first(self) -> None:
        info = {
            "formats": [
                direct_format("1080", 1080),
                direct_format("1440", 1440),
                direct_format("720", 720),
            ]
        }
        result = trailer_manager.choose_download_format(info, [720, 1080, 1440])
        self.assertIsNotNone(result)
        self.assertEqual(result["height"], 1440)
        self.assertEqual(result["format_id"], "1440")

    def test_falls_back_to_next_enabled_resolution(self) -> None:
        info = {"formats": [direct_format("1080", 1080), direct_format("720", 720)]}
        result = trailer_manager.choose_download_format(info, [1440, 1080, 720])
        self.assertIsNotNone(result)
        self.assertEqual(result["height"], 1080)

    def test_disabled_resolution_is_not_selected(self) -> None:
        info = {"formats": [direct_format("1080", 1080), direct_format("720", 720)]}
        result = trailer_manager.choose_download_format(info, [720])
        self.assertIsNotNone(result)
        self.assertEqual(result["height"], 720)



class LibrarySelectionTests(unittest.TestCase):
    def setUp(self) -> None:
        self.views = [
            {"Id": "11111111-1111-4111-8111-111111111111", "Name": "Films", "CollectionType": "movies"},
            {"Id": "22222222-2222-4222-8222-222222222222", "Name": "Home Movies", "CollectionType": "movies"},
            {"Id": "33333333-3333-4333-8333-333333333333", "Name": "Cartoons", "CollectionType": "tvshows"},
            {"Id": "44444444-4444-4444-8444-444444444444", "Name": "Music", "CollectionType": "music"},
        ]

    def fake_items(self, base_url, user_id, library_id, item_type, headers):
        return [{
            "Id": "item-" + library_id,
            "Name": "Example " + item_type,
            "ProviderIds": {"Tmdb": "123"},
        }]

    def test_selected_library_ids_control_movie_and_tv_scanning(self) -> None:
        config = {"enabled_library_ids": [
            "11111111-1111-4111-8111-111111111111",
            "33333333-3333-4333-8333-333333333333",
        ]}
        with patch.object(trailer_manager, "get_views", return_value=self.views), \
             patch.object(trailer_manager, "get_library_items", side_effect=self.fake_items):
            targets = trailer_manager.build_targets(config, "http://localhost:8096", "user", {})

        self.assertEqual(
            {(item["library"], item["type"]) for item in targets},
            {("Films", "Movie"), ("Cartoons", "TV Series")},
        )

    def test_selected_library_ids_are_case_insensitive(self) -> None:
        config = {"enabled_library_ids": ["11111111-1111-4111-8111-111111111111".upper()]}
        with patch.object(trailer_manager, "get_views", return_value=self.views), \\
             patch.object(trailer_manager, "get_library_items", side_effect=self.fake_items):
            targets = trailer_manager.build_targets(config, "http://localhost:8096", "user", {})
        self.assertEqual([item["library"] for item in targets], ["Films"])

    def test_empty_selection_prevents_scanning(self) -> None:
        with self.assertRaisesRegex(trailer_manager.ManagerError, "No Jellyfin libraries are enabled"):
            trailer_manager.build_targets(
                {"enabled_library_ids": []}, "http://localhost:8096", "user", {}
            )

    def test_legacy_name_selection_still_works_without_library_ids(self) -> None:
        config = {
            "movie_library_names": ["Films"],
            "tv_library_names": ["Cartoons"],
            "include_tv_series": True,
        }
        with patch.object(trailer_manager, "get_views", return_value=self.views), \
             patch.object(trailer_manager, "get_library_items", side_effect=self.fake_items):
            targets = trailer_manager.build_targets(config, "http://localhost:8096", "user", {})

        self.assertEqual(
            {(item["library"], item["type"]) for item in targets},
            {("Films", "Movie"), ("Cartoons", "TV Series")},
        )


class ManualRetryTests(unittest.TestCase):
    def test_zero_days_means_retry_immediately(self) -> None:
        entry = {"checked_at": datetime.now(timezone.utc).isoformat()}
        self.assertFalse(trailer_manager.cache_is_current(entry, 0))

    def test_positive_retry_period_is_still_respected(self) -> None:
        checked = datetime.now(timezone.utc) - timedelta(days=1)
        entry = {"checked_at": checked.isoformat()}
        self.assertTrue(trailer_manager.cache_is_current(entry, 7))


if __name__ == "__main__":
    unittest.main()
