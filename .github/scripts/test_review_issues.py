import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from review_issues import handled_issues, mark_in_review


class IntegrationHistoryTests(unittest.TestCase):
    def test_selects_merged_branches_and_trailers_only_in_this_push(self):
        with tempfile.TemporaryDirectory() as folder:
            def git(*args, stdin=None):
                return subprocess.run(
                    ["git", "-C", folder, *args], input=stdin, text=True,
                    capture_output=True, check=True
                ).stdout.strip()

            git("init", "-q")
            git("config", "user.name", "Fixture")
            git("config", "user.email", "fixture@example.test")
            tree = git("mktree", stdin="")

            def commit(message, *parents):
                args = [arg for parent in parents for arg in ("-p", parent)]
                return git("commit-tree", tree, *args, "-m", message)

            base = commit("Previous push")
            feature = commit("Mention #999\n\nApplicationLog-Review-Issue: 998", base)
            second = commit("Fix another issue", base)
            unrelated = commit("Unmerged work", base)
            for number, tip in [(10, base), (20, feature), (21, second), (22, unrelated)]:
                git("update-ref", f"refs/remotes/origin/2026-12-10-issue-{number}-fixture", tip)
            merge = commit("Integrate (#997)\n\nApplicationLog-Review-Issue: 20\nApplicationLog-Review-Issue: 23", base, feature, second)
            direct = commit("Fast forward", merge)
            git("update-ref", "refs/remotes/origin/2026-12-10-issue-24-fixture", direct)
            previous = Path.cwd()
            try:
                os.chdir(folder)
                self.assertEqual(handled_issues(base, direct), [20, 21, 23, 24])
                self.assertEqual(handled_issues(merge, direct), [24])
                self.assertEqual(handled_issues(direct, direct), [])
            finally:
                os.chdir(previous)


class StatusTests(unittest.TestCase):
    @patch("review_issues.github_issue")
    def test_updates_open_issue_and_checks_api_result(self, api):
        api.side_effect = [{"state": "open", "status": None},
                           {"state": "open", "status": {"name": "In review"}}]
        mark_in_review("owner/repo", 20)
        self.assertEqual(api.call_count, 2)
        api.assert_called_with("owner/repo", 20, "--method", "PATCH", "-f", "status=In review")

    @patch("review_issues.github_issue")
    def test_skips_closed_issues_prs_and_issues_already_in_review(self, api):
        for issue in [{"state": "closed"}, {"state": "open", "pull_request": {}},
                      {"state": "open", "status": {"name": "In review"}}]:
            with self.subTest(issue=issue):
                api.reset_mock()
                api.return_value = issue
                mark_in_review("owner/repo", 20)
                api.assert_called_once_with("owner/repo", 20)

    @patch("review_issues.github_issue")
    def test_fails_when_github_ignores_status_update(self, api):
        api.return_value = {"state": "open", "status": {"name": "Todo"}}
        with self.assertRaisesRegex(RuntimeError, "#20"):
            mark_in_review("owner/repo", 20)