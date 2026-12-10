---
name: applicationlog-issues
description: Work through open GitHub issues in bjoernstorkholm/ApplicationLog when asked to run the issue workflow manually or on a schedule.
---

# ApplicationLog issue workflow

## Prompt for a workspace agent

Work through the open issues in bjoernstorkholm/ApplicationLog using the applicationlog-issues skill. Read the issue descriptions and latest comments. Implement and verify each actionable change on its own date-prefixed feature branch. Report the outcome for each issue.

## Each run

1. Read the repository instructions. Fetch the current default branch and list open issues with pagination. If the list is empty, report that and finish.
2. For each issue, inspect its comments, linked pull requests, existing branches and current implementation. Skip work already completed or actively owned. Record what you verified. If an issue is ambiguous, report the specific decision needed and continue with independent issues.
3. Start each actionable issue from the current default branch on a separate local branch named YYYY-MM-DD-issue-N-short-description. Use the actual run date and issue number. On a later run, resume an existing issue branch after checking its status and changes. Preserve unrelated edits.
4. Implement the smallest change that satisfies the issue, following the applicable AGENTS.md files. Cover a reported regression with a focused test. In ApplicationLog, restore and build ApplicationLog.slnx in Release and run its tests. Run relevant UI checks against temporary fixtures.
5. When authorized to integrate into `Development`, add a separate `ApplicationLog-Review-Issue: N` Git trailer for each handled issue to its integration merge commit. The successful push workflow uses these trailers or the merged feature branch tips to identify issues. Verify the `mark-in-review` job result before reporting a status change.
6. Report each issue number, branch, changes, checks and remaining blockers. Follow the run owner's explicit permissions for commits, pushes, pull requests, comments and closing issues. Preserve unfinished work for the next run.

For recurring use, configure the workspace agent with the ApplicationLog repository, GitHub issue access, the prompt above and the owner's chosen schedule.