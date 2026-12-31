import hashlib
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from publish_windows import publish


class PublishTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name)
        self.names = ["Monetail_1.0.0.0.msixbundle", "Monetail.cer"]
        self.digests = []
        for n in self.names:
            data = ("fixture only: " + n).encode()
            (self.directory / n).write_bytes(data)
            self.digests.append(hashlib.sha256(data).hexdigest())
        self.draft = {"id": 18, "draft": True, "tag_name": "v1.0.0",
                      "assets": [{"name": n, "digest": "sha256:" + d, "state": "uploaded"}
                                 for n, d in zip(self.names, self.digests)]}
        self.ops = []
        self.reject = None
        repo = patch.dict(os.environ, GITHUB_REPOSITORY="example/test")
        repo.start()
        self.addCleanup(repo.stop)

    def gate(self, tag, sha, draft=None):
        op = "initial" if draft is None else "final"
        self.ops.append(op)
        if self.reject == op:
            raise ValueError("gate rejected")

    def gh(self, *args):
        if args[:2] == ("release", "create"):
            self.assertIn("--draft", args)
            self.assertIn("--verify-tag", args)
            self.assertNotIn("--clobber", args)
            self.ops.append("create draft")
            if self.reject == "upload":
                raise OSError("upload failed")
            return ""
        if args[:2] == ("release", "view"):
            return json.dumps({"databaseId": 18})
        if args == ("api", "repos/example/test/releases/18"):
            self.ops.append("verify assets")
            return json.dumps(self.draft)
        self.assertEqual(("api", "--method", "PATCH", "repos/example/test/releases/18", "-F", "draft=false"), args)
        self.ops.append("publish")
        return json.dumps({"id": 18, "draft": False, "tag_name": "v1.0.0", "html_url": "fixture"})

    def run_publish(self):
        publish("v1.0.0", "a" * 40, self.directory, *self.digests, gh=self.gh, gate=self.gate)

    def test_validated_draft_only(self):
        self.run_publish()
        self.assertEqual(["initial", "create draft", "final", "verify assets", "publish"], self.ops)

    def test_missing_or_changed_signed_input_never_creates_release(self):
        (self.directory / self.names[1]).write_bytes(b"changed")
        with self.assertRaises(ValueError):
            self.run_publish()
        self.assertFalse(self.ops)

    def test_preflight_tag_move_or_failed_upload_never_publishes(self):
        for self.reject in ("initial", "upload", "final"):
            with self.subTest(reject=self.reject):
                self.ops.clear()
                with self.assertRaises((OSError, ValueError)):
                    self.run_publish()
                self.assertNotIn("publish", self.ops)

    def test_draft_or_assets_changed_never_publishes(self):
        for replacement in ({"id": 19}, {"draft": False}, {"tag_name": "v1.0.1"},
                            {"assets": self.draft["assets"][:1]}, {"assets": self.draft["assets"] * 2},
                            {"assets": [self.draft["assets"][0], {**self.draft["assets"][1], "digest": "incorrect"}]}):
            with self.subTest(replacement=replacement), patch.dict(self.draft, replacement):
                self.ops.clear()
                with self.assertRaises(ValueError):
                    self.run_publish()
                self.assertNotIn("publish", self.ops)
