"""署名もインストールもせず、実際のBundle・内部パッケージ・App Installerを照合する。"""

import argparse
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from zipfile import ZipFile

from appinstaller import package_version


def require(condition, message):
    if not condition:
        raise ValueError(message)


def check_architecture(executable, machine):
    with executable as file:
        require(file.read(2) == b"MZ", "製品EXEの形式が不正です。")
        file.seek(0x3c)
        offset, = struct.unpack("<I", file.read(4))
        file.seek(offset)
        require(file.read(4) == b"PE\x00\x00" and struct.unpack("<H", file.read(2))[0] == machine,
                "製品EXEのCPU種別がManifestと一致しません。")


def check_package(bundle, entry, identity):
    arch = entry.attrib["Architecture"]
    with tempfile.TemporaryFile() as content:
        with bundle.open(entry.attrib["FileName"]) as source:
            shutil.copyfileobj(source, content)
        with ZipFile(content) as package:
            names = set(package.namelist())
            require("AppxSignature.p7x" not in names, "内部パッケージが署名済みです。")
            root = ET.fromstring(package.read("AppxManifest.xml"))
            actual = root.find("{*}Identity").attrib
            require(all(actual.get(key) == value for key, value in identity.items()) and
                    actual["ProcessorArchitecture"].lower() == arch, f"{arch}: パッケージ識別子または版が不一致です。")
            families = root.findall("./{*}Dependencies/{*}TargetDeviceFamily")
            actual_families = [(f.get("Name"), f.get("MinVersion")) for f in families]
            require(actual_families == [("Windows.Desktop", "10.0.26300.0")],
                    f"{arch}: 製品の対象OSと最低ビルドが不一致です: {actual_families}")
            apps = root.findall("./{*}Applications/{*}Application")
            require(len(apps) == 1 and apps[0].attrib["Id"] == "App", f"{arch}: Application.Idが不一致です。")
            executable = apps[0].attrib["Executable"].replace("\\", "/")
            check_architecture(package.open(executable), {"x64": 0x8664, "arm64": 0xaa64}[arch])
            with tempfile.TemporaryDirectory() as tmp:
                assembly = Path(tmp) / "Monetail.WinUI.dll"
                with package.open("Monetail.WinUI.dll") as source, assembly.open("wb") as target:
                    shutil.copyfileobj(source, target)
                subprocess.run(["dotnet", "run", "--file", str(Path(__file__).with_name("check-storage.cs")),
                                "--", str(assembly), "packaged"], check=True)
            file_names = {name.rsplit("/", 1)[-1].lower() for name in names}
            require({"coreclr.dll", "microsoft.ui.xaml.dll"} <= file_names,
                    f"{arch}: .NETまたはWindows App SDKの自己完結資材がありません。")
            dependencies = [item.attrib["Name"] for item in root.findall("./{*}Dependencies/{*}PackageDependency")]
            require(not any("windowsappruntime" in name.lower() for name in dependencies),
                    f"{arch}: Windows App SDKが外部パッケージ依存です。")
            print(f"{arch}: {executable}・自己完結ランタイムを確認。追加MSIX依存: {', '.join(dependencies) or 'なし'}")


def verify(directory, tag, base_url):
    version = package_version(tag)
    name = f"Monetail_{version}.msixbundle"
    base = base_url.rstrip("/") + "/"
    identity = {"Name": "Monetail", "Publisher": "CN=Monetail", "Version": version}
    with ZipFile(directory / name) as bundle:
        require("AppxSignature.p7x" not in bundle.namelist(), "未署名Bundleを指定してください。")
        root = ET.fromstring(bundle.read("AppxMetadata/AppxBundleManifest.xml"))
        actual = root.find("{*}Identity").attrib
        require(all(actual.get(k) == v for k, v in identity.items()), "Bundleの識別子または版が不一致です。")
        applications = [p for p in root.findall("./{*}Packages/{*}Package") if p.get("Type") == "application"]
        require(sorted(p.attrib["Architecture"] for p in applications) == ["arm64", "x64"], "製品アーキテクチャが不一致です。")
        for application in applications:
            require(application.attrib["Version"] == version, "構成パッケージの版が不一致です。")
            check_package(bundle, application, identity)
    installer = ET.parse(directory / "Monetail.appinstaller").getroot()
    ns = "{http://schemas.microsoft.com/appx/appinstaller/2018}"
    require(installer.tag == ns + "AppInstaller" and installer.attrib == {"Uri": base + "Monetail.appinstaller", "Version": version},
            "App Installerの識別または版が不一致です。")
    require([child.tag for child in installer] == [ns + "MainBundle", ns + "UpdateSettings"] and
            installer[0].attrib == {**identity, "Uri": base + name}, "MainBundleと実際の配布物が不一致です。")
    settings = installer[1]
    require([child.tag for child in settings] == [ns + "OnLaunch"] and
            settings[0].attrib == {"HoursBetweenUpdateChecks": "0", "ShowPrompt": "false", "UpdateBlocksActivation": "false"},
            "App Installerの更新条件が不一致です。")
    print(f"{name}: 未署名BundleとApp Installerの識別子・版・URL・更新条件が一致しました。")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("tag")
    parser.add_argument("base_url")
    args = parser.parse_args()
    verify(args.directory, args.tag, args.base_url)
