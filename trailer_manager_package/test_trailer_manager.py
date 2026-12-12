"""Focused unit tests for resolution priority and manual retry timing."""

from __future__ import annotations

import importlib.util
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path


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
