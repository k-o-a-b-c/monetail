import tempfile
import unittest
from pathlib import Path
import xml.etree.ElementTree as ET

from appinstaller import package_version, write_appinstaller


class AppInstallerTests(unittest.TestCase):
    def test_first_release_and_upper_bound(self):
        self.assertEqual("1.0.0.0", package_version("v1.0.0"))
        self.assertEqual("65535.65535.65535.0", package_version("v65535.65535.65535"))

    def test_invalid_tags(self):
        for tag in ("v0.1.0", "v65536.0.0", "v1.65536.0", "v1.0.65536", "1.2.3", "v1.2.3.4",
                    "v1.02.3", "v1.2.3-beta"):
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                package_version(tag)

    def test_directory_and_https(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            base = "https://host.invalid/catalog/windows/"
            write_appinstaller("v1.2.3", base, directory)
            root = ET.parse(directory / "Monetail.appinstaller").getroot()
            self.assertEqual(base + "Monetail.appinstaller", root.get("Uri"))
            self.assertEqual(base + "Monetail_1.2.3.0.msixbundle", root.find("{*}MainBundle").get("Uri"))
            for invalid in ("", "http://host.invalid", "https://", base + "?x", base + "#x",
                            "https://user:pw@host.invalid/"):
                with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                    write_appinstaller("v1.0.0", invalid, directory)
