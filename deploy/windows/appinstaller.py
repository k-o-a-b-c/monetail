"""リリースタグと配布先から標準App Installerを作る。署名・公開は行わない。"""

import argparse
from pathlib import Path
import re
from urllib.parse import urlsplit
import xml.etree.ElementTree as ET


def package_version(tag):
    if not re.fullmatch(r"v[1-9][0-9]{0,4}(?:\.(?:0|[1-9][0-9]{0,4})){2}", tag):
        raise ValueError("タグには vMAJOR.MINOR.PATCH を指定してください。")
    parts = tag[1:].split(".")
    if any(int(part) > 65535 for part in parts):
        raise ValueError("MSIXの版の各要素は65535以下です。")
    return ".".join([*parts, "0"])


def write_appinstaller(tag, base_url, directory):
    version = package_version(tag)
    url = urlsplit(base_url)
    if (url.scheme != "https" or not url.hostname or url.username is not None or
            url.password is not None or url.query or url.fragment):
        raise ValueError("配布先は認証情報・クエリ・フラグメントを含まないHTTPSディレクトリです。")
    base = base_url.rstrip("/") + "/"
    root = ET.Element("AppInstaller", xmlns="http://schemas.microsoft.com/appx/appinstaller/2018",
                      Uri=base + "Monetail.appinstaller", Version=version)
    ET.SubElement(root, "MainBundle", Name="Monetail", Publisher="CN=Monetail",
                  Version=version, Uri=base + f"Monetail_{version}.msixbundle")
    ET.SubElement(ET.SubElement(root, "UpdateSettings"), "OnLaunch",
                  HoursBetweenUpdateChecks="0", ShowPrompt="false", UpdateBlocksActivation="false")
    directory.mkdir(parents=True, exist_ok=True)
    ET.indent(root)
    ET.ElementTree(root).write(directory / "Monetail.appinstaller", encoding="utf-8", xml_declaration=True)
    return version


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("base_url")
    parser.add_argument("output_directory", type=Path)
    args = parser.parse_args()
    print(write_appinstaller(args.tag, args.base_url, args.output_directory))
