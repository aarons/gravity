import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import moderation


class ModerationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.content = Path(temp.name)
        (self.content / "folder").mkdir()
        (self.content / "folder/地图.json").write_bytes(b"{}")
        (self.content / "Gravity.dll").write_bytes(b"mod")

    def test_content_key_uses_sorted_utf8_paths_and_raw_file_digests(self):
        self.assertEqual(moderation.content_key(self.content),
                         "abf439b3ec12aa30bcae5bae5e5d922fb822cc60b3e33a9500898e7fc4f5ffba")
        (self.content / "linked").symlink_to(self.content / "Gravity.dll")
        with self.assertRaisesRegex(ValueError, "Linked"):
            moderation.content_key(self.content)

    @patch("moderation.HTTPSConnection")
    def test_review_states_and_errors(self, connect):
        connection = connect.return_value
        response = connection.getresponse.return_value
        for http, body, expected in [
            (200, {"item": "123", "state": "approved"}, 0),
            (200, {"item": "123", "state": "waiting"}, 2),
            (200, {"item": "123", "state": "not-approved", "rules": [3]}, 3),
            (404, {}, 4), (503, {}, 5),
            (200, {"item": "456", "state": "approved"}, 5),
            (200, {"item": "123", "state": "unexpected"}, 5),
            (200, {"item": "123", "state": "not-approved", "rules": [True]}, 5),
        ]:
            with self.subTest(http=http, body=body):
                response.status = http
                response.read.return_value = json.dumps(body).encode()
                with patch("builtins.print") as output:
                    self.assertEqual(moderation.status("123", self.content), expected)
                    if expected == 3:
                        output.assert_any_call("Workshop rules:", "3")
                connection.request.assert_called_with("GET", f"/v1/123-{moderation.content_key(self.content)}.json")
                connection.close.assert_called()
