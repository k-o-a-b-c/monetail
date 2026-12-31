"""保護されたmainからの手動リリースを読み取り専用で検査し、タグの確定コミットだけを返す。"""

import argparse
import json
import os
import re
import subprocess
import sys

from appinstaller import package_version


REPOSITORY = "k-o-a-b-c/monetail"
ENVIRONMENT = "windows-signing"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def commit_sha(value):
    require(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{40}", value), "完全なコミットSHAが必要です。")
    return value


def api(path):
    result = subprocess.run(
        ["gh", "api", "--method", "GET", f"repos/{REPOSITORY}/{path}"],
        check=True, capture_output=True, encoding="utf-8",
    )
    return json.loads(result.stdout)


def tag_commit(get, tag):
    ref = get(f"git/ref/tags/{tag}")
    require(ref["ref"] == f"refs/tags/{tag}", "完全一致の既存タグが必要です。")
    obj = ref["object"]
    while obj["type"] == "tag":
        obj = get(f"git/tags/{commit_sha(obj['sha'])}")["object"]
    require(obj["type"] == "commit", "タグの対象がコミットではありません。")
    return commit_sha(obj["sha"])


def check_environment(get):
    base = f"environments/{ENVIRONMENT}"
    environment = get(base)
    require(environment["name"] == ENVIRONMENT, "署名専用Environmentが必要です。")
    policy = environment["deployment_branch_policy"]
    require(policy and policy["custom_branch_policies"] is True and policy["protected_branches"] is False,
            "署名専用Environmentはmainブランチだけに制限してください。")
    rules = get(f"{base}/deployment-branch-policies")
    branches = rules["branch_policies"]
    require(rules["total_count"] == len(branches) == 1 and branches[0]["name"] == "main" and
            branches[0].get("type") == "branch", "署名専用Environmentにはmainブランチの規則だけが必要です。")


def check_releases(get, tag, draft_id):
    candidate = tuple(map(int, package_version(tag).split(".")))
    has_previous = found_draft = False
    page = 1
    while True:
        releases = get(f"releases?per_page=100&page={page}")
        require(isinstance(releases, list), "Release一覧を確認できません。")
        for release in releases:
            existing = release["tag_name"]
            if draft_id is not None and release["id"] == draft_id:
                require(existing == tag and release["draft"] is True, "作成したDraft Releaseを確認できません。")
                found_draft = True
            elif existing.startswith("v"):
                previous = tuple(map(int, package_version(existing).split(".")))
                require(previous < candidate, "既存のWindows Releaseと同じ版・古い版は配布できません。")
                if release["draft"] is False:
                    has_previous = True
        if len(releases) < 100:
            break
        page += 1
    require(has_previous or tag == "v1.0.0", "Windowsの初回リリースはv1.0.0です。")
    require(draft_id is None or found_draft, "作成したDraft Releaseが一覧にありません。")


def verify(tag, expected_sha=None, draft_id=None, *, env=os.environ, get=api):
    package_version(tag)
    require(env["GITHUB_REPOSITORY"] == REPOSITORY and env["GITHUB_EVENT_NAME"] == "workflow_dispatch"
            and env["GITHUB_REF"] == "refs/heads/main" and env["GITHUB_REF_PROTECTED"] == "true",
            "対象リポジトリの保護mainから手動実行してください。")
    require(draft_id is None or (draft_id > 0 and expected_sha is not None), "Draft確認には事前に確定したSHAが必要です。")
    dispatched = commit_sha(env["GITHUB_SHA"])
    branch = get("branches/main")
    require(branch["name"] == "main" and branch["protected"] is True, "現在のmainが保護されていません。")
    sha = tag_commit(get, tag)
    require(expected_sha is None or sha == expected_sha, "リリースタグの対象SHAが変わりました。")
    for head in {dispatched, commit_sha(branch["commit"]["sha"])}:
        if sha != head:
            comparison = get(f"compare/{sha}...{head}?per_page=1")
            require(comparison["merge_base_commit"]["sha"] == sha, "タグは実行時点および現在のmainの履歴に必要です。")
    check_environment(get)
    for workflow in ("tests.yml", "windows-package.yml"):
        # status=successで絞ると、より新しい失敗・実行中の記録を見落とす。
        query = f"event=push&branch=main&head_sha={sha}&per_page=1"
        runs = get(f"actions/workflows/{workflow}/runs?{query}")["workflow_runs"]
        require(len(runs) == 1, f"{workflow}: 対象コミットのmain push結果がありません。")
        run = runs[0]
        require(run["head_sha"] == sha and run["head_branch"] == "main" and run["event"] == "push"
                and run["head_repository"]["full_name"] == REPOSITORY
                and run["status"] == "completed" and run["conclusion"] == "success",
                f"{workflow}: 対象コミットの最新main push成功が必要です。")
    check_releases(get, tag, draft_id)
    return sha


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("--expected-sha")
    parser.add_argument("--draft-id", type=int)
    args = parser.parse_args()
    try:
        print(verify(args.tag, args.expected_sha, args.draft_id))
    except subprocess.CalledProcessError:
        sys.exit("GitHub APIの読み取りに失敗しました。権限・到達性・対象の存在を確認してください。")
    except (KeyError, TypeError, ValueError) as error:
        sys.exit(f"署名前検査を停止しました: {error}")


if __name__ == "__main__":
    main()
