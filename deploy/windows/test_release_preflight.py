"""署名前と公開直前に同じ読み取り専用検査を通す。実リポジトリや資格情報は利用しない。"""

import contextlib
import io
import subprocess
import sys
import unittest
from unittest.mock import patch

import release_preflight as gate


SHA = "a" * 40
MAIN = "b" * 40
TAG_OBJECT = "c" * 40
ENV = {"GITHUB_REPOSITORY": gate.REPOSITORY, "GITHUB_EVENT_NAME": "workflow_dispatch",
       "GITHUB_REF": "refs/heads/main", "GITHUB_REF_PROTECTED": "true", "GITHUB_SHA": MAIN}
BRANCH = {"type": "branch", "name": "main"}
ENV_PATH = "environments/windows-signing"
PAGE = "releases?per_page=100&page="
FIRST_TAG = "v1.0.0"


def run_path(name):
    return f"actions/workflows/{name}/runs?event=push&branch=main&head_sha={SHA}&per_page=1"


def responses(tag=FIRST_TAG):
    result = {
        f"git/ref/tags/{tag}": {"ref": f"refs/tags/{tag}", "object": {"type": "tag", "sha": TAG_OBJECT}},
        f"git/tags/{TAG_OBJECT}": {"object": {"type": "commit", "sha": SHA}},
        "branches/main": {"name": "main", "protected": True, "commit": {"sha": MAIN}},
        f"compare/{SHA}...{MAIN}?per_page=1": {"merge_base_commit": {"sha": SHA}},
        ENV_PATH: {"name": "windows-signing", "deployment_branch_policy": {
            "custom_branch_policies": True, "protected_branches": False}},
        ENV_PATH + "/deployment-branch-policies": {"total_count": 1, "branch_policies": [BRANCH]},
        PAGE + "1": [],
    }
    for workflow in ("tests.yml", "windows-package.yml"):
        result[run_path(workflow)] = {"workflow_runs": [{
            "event": "push", "head_sha": SHA, "head_branch": "main", "status": "completed",
            "conclusion": "success", "head_repository": {"full_name": gate.REPOSITORY},
        }]}
    return result


def release(id_, tag, draft=False):
    return {"id": id_, "tag_name": tag, "draft": draft}


class ReleasePreflightTests(unittest.TestCase):
    def verify(self, data, tag=FIRST_TAG, env=ENV, **args):
        return gate.verify(tag, env=env, get=data.__getitem__, **args)

    def test_exact_sha_for_existing_tag_on_both_main_histories(self):
        self.assertEqual(self.verify(responses()), SHA)
        data = responses()
        data[f"git/ref/tags/{FIRST_TAG}"]["object"] = {"type": "commit", "sha": SHA}
        self.assertEqual(self.verify(data, expected_sha=SHA), SHA)
        with self.assertRaises(ValueError):
            self.verify(data, expected_sha=MAIN)
        for key, value in (("GITHUB_EVENT_NAME", "pull_request"), ("GITHUB_REF", "refs/tags/v1.0.0"),
                           ("GITHUB_REF_PROTECTED", "false"), ("GITHUB_REPOSITORY", "elsewhere/repo")):
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.verify(data, env={**ENV, key: value})
        data["branches/main"]["protected"] = False
        with self.assertRaises(ValueError):
            self.verify(data)

    def test_off_main_and_missing_environment_are_not_accepted(self):
        data = responses()
        other = "d" * 40
        data["branches/main"]["commit"]["sha"] = other
        data[f"compare/{SHA}...{other}?per_page=1"] = {"merge_base_commit": {"sha": MAIN}}
        with self.assertRaises(ValueError):
            self.verify(data)
        data = responses()
        del data[ENV_PATH]
        with self.assertRaises(KeyError):
            self.verify(data)

    def test_only_one_explicit_main_branch_rule(self):
        for policies in ([], [BRANCH, BRANCH], [{"name": "main", "type": "tag"}],
                         [{"name": "*", "type": "branch"}], [{"name": "main"}]):
            data = responses()
            data[ENV_PATH + "/deployment-branch-policies"] = {"total_count": len(policies), "branch_policies": policies}
            with self.subTest(policies=policies), self.assertRaises(ValueError):
                self.verify(data)
        for branch_policy in (None, {"custom_branch_policies": False, "protected_branches": True}):
            data = responses()
            data[ENV_PATH]["deployment_branch_policy"] = branch_policy
            with self.subTest(branch_policy=branch_policy), self.assertRaises(ValueError):
                self.verify(data)

    def test_each_latest_ci_must_be_success_for_matching_repo_main_push_and_sha(self):
        for workflow in ("tests.yml", "windows-package.yml"):
            for key, value in (("event", "pull_request"), ("head_branch", "feature"),
                               ("head_repository", {"full_name": "other/repo"}), ("head_sha", MAIN),
                               ("status", "in_progress"), ("conclusion", "failure"), ("conclusion", "skipped")):
                data = responses()
                data[run_path(workflow)]["workflow_runs"][0][key] = value
                with self.subTest(workflow=workflow, key=key), self.assertRaises(ValueError):
                    self.verify(data)
            data = responses()
            data[run_path(workflow)]["workflow_runs"] = []
            with self.assertRaises(ValueError):
                self.verify(data)

    def test_first_version_and_numeric_monotonicity_across_all_pages(self):
        tag = "v1.10.0"
        data = responses(tag)
        with self.assertRaises(ValueError):
            self.verify(data, tag)
        data[PAGE + "1"] = [release(i, f"api-v1.0.{i}") for i in range(100)]
        data[PAGE + "2"] = [release(101, "v1.9.9")]
        self.assertEqual(self.verify(data, tag), SHA)
        for existing in (tag, "v2.0.0"):
            data[PAGE + "2"].append(release(102, existing, draft=True))
            with self.subTest(existing=existing), self.assertRaises(ValueError):
                self.verify(data, tag)
            data[PAGE + "2"].pop()

    def test_only_current_draft_may_exist_and_must_be_found_before_publish(self):
        data = responses()
        data[PAGE + "1"] = [release(17, FIRST_TAG, draft=True)]
        self.assertEqual(self.verify(data, expected_sha=SHA, draft_id=17), SHA)
        for args in ({}, {"expected_sha": SHA, "draft_id": 18}, {"draft_id": 17}):
            with self.subTest(args=args), self.assertRaises(ValueError):
                self.verify(data, **args)
        for bad in (release(17, "v1.1.0", True), release(17, FIRST_TAG, False)):
            data[PAGE + "1"] = [bad]
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.verify(data, expected_sha=SHA, draft_id=17)
        data[PAGE + "1"] = []
        with self.assertRaises(ValueError):
            self.verify(data, expected_sha=SHA, draft_id=17)

    def test_cli_uses_get_only_and_prints_no_sha_on_api_failure(self):
        import json
        data = responses()
        def gh(command, **kwargs):
            self.assertEqual(command[:4], ["gh", "api", "--method", "GET"])
            path = command[4].removeprefix(f"repos/{gate.REPOSITORY}/")
            if path not in data:
                raise subprocess.CalledProcessError(1, command)
            return subprocess.CompletedProcess(command, 0, stdout=json.dumps(data[path]))
        with patch("subprocess.run", side_effect=gh), patch.dict("os.environ", ENV, clear=True), \
                patch.object(sys, "argv", ["release_preflight.py", FIRST_TAG]):
            with contextlib.redirect_stdout(io.StringIO()) as output:
                gate.main()
            self.assertEqual(output.getvalue(), SHA + "\n")
            del data[PAGE + "1"]
            with contextlib.redirect_stdout(io.StringIO()) as output, self.assertRaises(SystemExit):
                gate.main()
            self.assertEqual(output.getvalue(), "")


if __name__ == "__main__":
    unittest.main()
