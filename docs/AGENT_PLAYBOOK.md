# Agent playbook: GitHub Copilot and Google Antigravity

This is how Sunil drives the two agents. The agents themselves follow `AGENTS.md`; this page is for the human.

## The one prompt

Every task starts with the same prompt, only the task id changes:

> Read AGENTS.md, then do task T-07 from TASKS.md. Create the branch task/T-07, make all "Done when" checks pass, tick the task, log it in docs/PROGRESS.md and open a pull request. If you are stuck after two attempts, write to docs/HANDOFF.md and stop.

Each task also exists as a GitHub issue (`T-01` ... `T-40`) labelled `copilot` or `antigravity`, so you can track them on the Issues tab.

## Golden rules for you

1. **One task per agent conversation.** Start a fresh chat for each task; long chats drift.
2. **Never let both tools work on the same task or the same files at once.** Use the schedule below; it only runs them in parallel where the files do not overlap.
3. **Merge in task order.** Before starting a task, pull `main` so the agent sees the merged work of earlier tasks.
4. **Check the "Done when" yourself** on every pull request before merging. CI must be green.
5. **Risk: High** tasks: read the diff, or ask Claude in the project thread to review the PR before merging.
6. If an agent edits a test to make it pass, deletes a CHECK constraint, or adds a paid/licensed package: reject the PR and restart the task.

## GitHub Copilot Pro

You can use Copilot in two ways. Use whichever is more comfortable; both read `AGENTS.md` and `.github/copilot-instructions.md`.

### A. Agent mode in VS Code (you watch it work)

1. Install VS Code, the .NET 10 SDK, Node 22 LTS and Docker Desktop (Testcontainers needs Docker running).
2. Clone the repo: `git clone https://github.com/sunilsoft9x/labsoft.git` and open the folder.
3. `git pull` on `main`.
4. Open the Copilot Chat view, switch the mode selector to **Agent**, pick the strongest model offered.
5. Paste the prompt with the task id.
6. Approve terminal commands as it asks (build, test). Do not approve anything that deletes files outside the repo or touches secrets.
7. When it says it is done, run `./scripts/test.sh` yourself, then let it commit, push the branch and open the PR (or do that yourself).

### B. Copilot coding agent on GitHub (it works in the cloud and opens a PR)

1. Open the task's issue on GitHub (for example `T-07`).
2. In **Assignees**, assign **Copilot**. It starts a session using `.github/workflows/copilot-setup-steps.yml` (installs .NET 10, Node 22; Docker is available there).
3. Copilot opens a draft PR and pushes commits to it. Follow progress on the PR.
4. To ask for changes, comment on the PR mentioning `@copilot` with what to fix.
5. Review and merge when "Done when" is met and CI is green.

Best for: backend tasks with clear tests (most `copilot` labelled tasks).

## Google Antigravity

1. Install Antigravity, plus the .NET 10 SDK, Node 22 LTS and Docker Desktop.
2. Clone the repo and open the folder as the workspace. Antigravity reads `AGENTS.md` and `GEMINI.md` automatically.
3. `git pull` on `main`.
4. Open the Agent Manager, start a new conversation, choose **Planning** mode and the strongest Gemini model offered.
5. Paste the prompt with the task id.
6. **Read the implementation plan it produces before approving.** Check it names the right task, the right files, and the tests from "Done when". Ask it to revise if not.
7. Let it run. For UI tasks, let it use its browser to click through the screen and attach screenshots.
8. Review its walkthrough, run `./scripts/test.sh`, then commit, push the branch and open the PR.

Best for: scaffolding, many-file changes, and web or mobile screens (most `antigravity` labelled tasks).

## Schedule

Rows run top to bottom. Tasks in the same row can run at the same time, one per tool.

| Step | Copilot | Antigravity |
| --- | --- | --- |
| 1 | | T-01 repo skeleton |
| 2 | | T-02 dev env and CI |
| 3 | T-03 domain model | |
| 4 | T-04 triggers, grants, RLS | |
| 5 | T-05 seed | |
| 6 | T-06 StockMath | |
| 7 | T-07 LedgerWriter | |
| 8 | T-08 transactions, RLS scope, idempotency | |
| 9 | T-09 Google sign-in | |
| 10 | T-10 permissions | T-18 web shell and login |
| 11 | T-11 departments and labs API | |
| 12 | T-12 students | |
| 13 | T-13 items, locations, scan | |
| 14 | T-14 issue (basket) | T-21 items, storage, student screens |
| 15 | T-15 return and settle | T-19 counter desk |
| 16 | T-16 outbox and receipts | T-20 returns screen |
| 17 | T-17 authorisation matrix | |
| 18 | T-22 Days loans | T-29 labels PDF (Copilot-style task, fine in Antigravity) |
| 19 | T-23 incidents | |
| 20 | T-24 purchase orders | |
| 21 | T-25 transfers, archive, merge | |
| 22 | T-26 holds and reminders | |
| 23 | T-27 low stock and integrity | |
| 24 | T-28 stocktake | |
| 25 | T-30 reports | |
| 26 | T-36 mobile auth endpoints | T-31 governance screens |
| 27 | T-35 backups | T-32 production compose |
| 28 | | T-33 Nginx and certificates |
| 29 | | T-34 Cloudflare Tunnel and Access |
| 30 | | T-37 Android app |
| 31 | T-38 load test | |
| 32 | T-39 security review (then Claude review) | |
| 33 | T-40 data migration and pilot (with you) | |

When a parallel pair finishes, merge the PR with the lower task number first, then rebase the other.

## When an agent gets stuck

1. Make sure it wrote its entry in `docs/HANDOFF.md` and pushed its branch.
2. Post in the Claude project thread: "T-xx is stuck, see HANDOFF.md on branch task/T-xx".
3. Claude reads the branch, fixes it or explains the problem, and pushes to the same branch. You review and merge as usual.

## Things only you can do

- Answer `docs/OPEN_QUESTIONS.md` items.
- Google Cloud Console: create OAuth client IDs (web now; Android in Phase 3).
- Cloudflare dashboard: tunnel, Access application, DNS (T-34 writes the exact steps).
- rclone remotes for Google Drive / OneDrive with university accounts (T-35 writes the steps).
- Pilot sign-off with the Lab Incharge (T-40).
