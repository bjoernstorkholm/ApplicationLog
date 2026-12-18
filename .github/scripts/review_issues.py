"""Move open ApplicationLog issues included in a tested Development push into review."""

import json
import os
import re
import subprocess


def git(*args):
    return subprocess.check_output(["git", *args], text=True)


def handled_issues(before, after):
    branches = {}
    refs = git("for-each-ref", "--format=%(objectname) %(refname:strip=3)", "refs/remotes/origin/")
    for ref in refs.splitlines():
        sha, branch = ref.split(" ", 1)
        match = re.fullmatch(r"\d{4}-\d{2}-\d{2}-issue-([1-9]\d*)-.+", branch)
        if match:
            branches.setdefault(sha, set()).add(int(match[1]))

    # Only the integration commits may nominate issues. Ignore mentions in feature history.
    format_string = "%H %P%x09%(trailers:key=ApplicationLog-Review-Issue,valueonly,separator=%x2c)"
    history = git("log", "--first-parent", "--format=" + format_string, f"{before}..{after}")
    numbers = set()
    for line in history.splitlines():
        commits, trailers = line.split("\t", 1)
        head, *parents = commits.split()
        numbers.update(branches.get(head, ()))  # Also handles fast-forwarded feature branches.
        if len(parents) < 2:
            continue
        for parent in parents[1:]:
            numbers.update(branches.get(parent, ()))
        if trailers:
            for number in trailers.split(","):
                if not re.fullmatch(r"[1-9]\d*", number):
                    raise ValueError(f"Invalid ApplicationLog-Review-Issue trailer on {head}")
                numbers.add(int(number))
    return sorted(numbers)


def github_issue(repository, number, *arguments):
    endpoint = f"repos/{repository}/issues/{number}"
    return json.loads(subprocess.check_output(["gh", "api", endpoint, *arguments], text=True))


def mark_in_review(repository, number):
    issue = github_issue(repository, number)
    if issue["state"] != "open" or "pull_request" in issue:
        print(f"#{number}: skipped {'pull request' if 'pull_request' in issue else 'closed issue'}")
        return
    if (issue.get("status") or {}).get("name") == "In review":
        print(f"#{number}: already In review")
        return

    updated = github_issue(repository, number, "--method", "PATCH", "-f", "status=In review")
    if updated["state"] != "open" or (updated.get("status") or {}).get("name") != "In review":
        raise RuntimeError(f"GitHub did not confirm In review for #{number}")
    print(f"#{number}: verified In review")


if __name__ == "__main__":
    before = os.environ["BEFORE_SHA"]
    if before == "0" * 40:
        before = "refs/remotes/origin/" + os.environ["DEFAULT_BRANCH"]
    numbers = handled_issues(before, os.environ["GITHUB_SHA"])
    if not numbers:
        print("No handled issues in this push.")
    failed = []
    for number in numbers:
        try:
            mark_in_review(os.environ["GITHUB_REPOSITORY"], number)
        except (subprocess.CalledProcessError, RuntimeError) as error:
            print(f"#{number}: {error}")
            failed.append(str(number))
    if failed:
        raise SystemExit("Failed to verify issues: " + ", ".join(failed))