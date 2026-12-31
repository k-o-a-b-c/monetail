"""検証済みBundle・公開CERのみを新規の下書きへ載せ、再照合して公開する。"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

from appinstaller import package_version


def run_gh(*args):
    return subprocess.run(["gh", *args], check=True, capture_output=True, text=True).stdout


def check_gate(tag, sha, draft_id=None):
    command = [sys.executable, str(Path(__file__).with_name("release_preflight.py")), tag, "--expected-sha", sha]
    if draft_id is not None:
        command.extend(["--draft-id", str(draft_id)])
    subprocess.run(command, check=True)


def publish(tag, sha, directory, bundle_digest, cert_digest, *, gh=run_gh, gate=check_gate):
    expected = {f"Monetail_{package_version(tag)}.msixbundle": bundle_digest, "Monetail.cer": cert_digest}
    for name, digest in expected.items():
        with (directory / name).open("rb") as asset:
            if hashlib.file_digest(asset, "sha256").hexdigest() != digest:
                raise ValueError(f"署名検証済みの成果物と一致しません: {name}")

    gate(tag, sha)  # 公開用権限でのみ見える既存の下書きも拒否する。
    repo = os.environ["GITHUB_REPOSITORY"]
    gh("release", "create", tag, "--repo", repo, "--draft", "--verify-tag", "--target", sha,
       "--title", f"Monetail {tag}", "--notes", "Windows用の署名済みMSIX Bundleと公開証明書です。",
       *(str(directory / name) for name in expected))
    draft_id = json.loads(gh("release", "view", tag, "--repo", repo, "--json", "databaseId"))["databaseId"]
    if type(draft_id) is not int or draft_id <= 0:
        raise ValueError("新しい下書きのIDが確認できません。")
    endpoint = f"repos/{repo}/releases/{draft_id}"
    gate(tag, sha, draft_id)
    draft = json.loads(gh("api", endpoint))
    if draft.get("id") != draft_id or draft.get("tag_name") != tag or draft.get("draft") is not True:
        raise ValueError("公開前の下書きが一致しません。")
    assets = draft["assets"]
    if (len(assets) != len(expected) or
            {a["name"]: a["digest"] for a in assets if a.get("state") == "uploaded"} !=
            {name: "sha256:" + digest for name, digest in expected.items()}):
        raise ValueError("アップロード済みのBundle・CERの内容が一致しません。")
    result = json.loads(gh("api", "--method", "PATCH", endpoint, "-F", "draft=false"))
    if result.get("id") != draft_id or result.get("draft") is not False or result.get("tag_name") != tag:
        raise ValueError("公開結果を確認できません。再実行せずReleaseの状態を確認してください。")
    print(result["html_url"])


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("tag")
    p.add_argument("sha")
    p.add_argument("directory", type=Path)
    p.add_argument("bundle_digest")
    p.add_argument("certificate_digest")
    args = p.parse_args()
    publish(args.tag, args.sha, args.directory, args.bundle_digest, args.certificate_digest)
