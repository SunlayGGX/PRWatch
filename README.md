# PR Watch

**[Website](https://sunlayggx.github.io/PRWatch/) · [Download for Windows](https://github.com/SunlayGGX/PRWatch/releases/latest/download/PRWatchSetup.exe)**

Windows tray app that watches the pull requests (merge requests) of GitHub, GitLab and Bitbucket Cloud repositories and tells you
which one needs you.

![PR Watch](docs/panel.png)

## Groups

- **Author**: pull requests you wrote. **Assigned**: the ones you review. **Unassigned**: open ones with no reviewer yet (plain list).
  **Closed**: merged or declined since the last check, greyed out with the result; *Clear all* or the × removes them, and they go by
  themselves after a day.
- Each row: title, repository and number, branch → target, how long it has been open, unresolved comments.
- **Click** a pull request: the browser tab already showing it comes forward (found with UI Automation in Chrome, Edge, Brave, Vivaldi,
  Opera, Firefox), or a new tab opens.

## Icons

Pull requests you wrote:
- blinking green: approved, checks passed, no conflict. **Right-click > Merge to target branch** merges it (repository's merge method),
  retargets the open pull requests based on its branch, then deletes the branch (kept when it lives in a fork).
- green with a yellow core: approved, but checks are running or failed, or there are conflicts.
- yellow: no review yet. Red: changes requested.

Pull requests you review: white while your review is awaited, green once you approved, commented or requested changes (white again
when the author answers you).

## Popups (Settings, each can be switched off; *Windows popups* switches them all)

- a pull request you wrote or review had no activity for 30 minutes;
- someone commented, approved or requested changes on your pull request;
- the author replied to your review;
- someone else's pull request has no reviewer after 1 hour, 4 hours, 1 day.

At most one popup per pull request every 30 minutes; what happens meanwhile is told in the next one. Several at once are grouped.

## Access

Paste a repository's web address in Settings. PR Watch reads it:

1. through the site's API, with the first login that works, in this order: a token saved in Settings (encrypted for your Windows
   account with DPAPI), git's saved login for the host (what `git push` uses, asked with `git credential fill`, never prompting),
   the sign-in of `gh` (GitHub CLI) or `glab` (GitLab CLI). Git logins that come from SSH keys can't be used, and GitLab's Git
   Credential Manager login is limited to push and pull, so GitLab usually needs `glab` or a token. Tokens: GitHub classic token with `repo`; GitLab personal access token with `api`;
   Bitbucket: an Atlassian API token (scopes `read:user`, `read:repository`, `write:repository`, `read:pullrequest`,
   `write:pullrequest` for Bitbucket) plus your Atlassian email.
2. When that fails, the *Access* dialog says why and offers: sign in with `gh`/`glab` (installed with winget if missing), paste a
   token, or let Claude read it.
3. **Claude**: a hidden `claude -p` (Claude Code, model Sonnet) reads it through your MCP connectors, else `gh`/`glab`, else Claude
   in Chrome. It costs tokens, so it runs every 30 minutes (Settings) and only while you use the PC (input in the last 5 minutes).
   Merging also falls back to Claude when the token may not merge.

Checks run every 15 minutes through the API (Settings; *Check automatically* turns them off; the refresh button checks now).

## Files

`%APPDATA%\PRWatch`:
- `settings.json`: repositories, tokens (encrypted), popups, intervals, window place.
- `state.json`: every pull request with what you were told about it, closed ones, last checks. Rewritten after each check and every
  minute, so a restart shows the last state at once and catches up (events while it was off pop up).
- `errors.log`: unexpected errors, if any.

One PR Watch per Windows session: starting it again brings the running one forward.

## Updates

It checks the latest GitHub release every 6 hours and installs it by itself (the running exe is renamed, the new one put in place,
then PR Watch restarts). Settings > *Check for update* does it now.

## Build

```
powershell -File build.ps1
```

Uses the C# compiler that ships with Windows (.NET Framework 4.x, WPF): no SDK, no package. It writes `build\PRWatch.exe`, runs its
self-test (`PRWatch.exe /selftest`), and writes the installer `dist\PRWatchSetup.exe` (also the uninstaller; `/quiet` installs with
the defaults). A release is tagged `v<version>` and carries `PRWatchSetup.exe` and `PRWatch.exe` (the updater downloads the latter).

Other switches: `PRWatch.exe /poll <url>` prints what one repository reads as (output redirected), `PRWatch.exe /demo <folder>`
draws the panel with sample data to `panel.png` and `settings.png`.

## Limits (0.0.2)

- Bitbucket Server / Data Center is not read through its API (Claude can read it).
- First 50 open pull requests per GitHub repository, 100 per GitLab project.
- GitHub team review requests do not count as yours.
