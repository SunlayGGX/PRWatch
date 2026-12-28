# PR Watch

**[Website](https://sunlayggx.github.io/PRWatch/) · [Download for Windows](https://github.com/SunlayGGX/PRWatch/releases/latest/download/PRWatchSetup.exe)**

Windows tray app that watches the pull requests (merge requests) of GitHub, GitLab and Bitbucket Cloud repositories and tells you
which one needs you.

![PR Watch](docs/panel.png)

## Groups

- **Author**: pull requests you wrote. **Assigned**: the ones you review. **Unassigned**: open ones with no reviewer yet (plain list).
  **Closed**: merged or declined since the last check, greyed out with the result; *Clear all* or the × removes them, and they go by
  themselves after a day.
- Each row: title, the author's picture (their name when there is none; on your own pull requests, its reviewers' instead, ringed
  green when they approved and red when they requested changes), repository and number, branch → target, how long it has been open,
  unresolved comments, and its review state (*Approved* green, *Changes requested* red, *Not reviewed* gray). Click the unresolved
  comments count to list the open threads (first comment, 3 lines at most); click one to open the pull request at that comment.
  A click anywhere else closes the list.
- **Click** a pull request: the browser tab already showing it comes forward (found with UI Automation in Chrome, Edge, Brave, Vivaldi,
  Opera, Firefox), or a new tab opens.
- **Right-click > Assign to me** (pull requests nobody reviews yet) adds you as a reviewer; where GitHub refuses a self-requested
  review, it assigns you instead. Through the API with your login, else Claude does it.
- **Right-click > Approve or request changes…** (pull requests you did not write) opens a dialog that names the pull request, with
  *Approve* (greyed once you approved), *Request changes* and a *With Claude* checkbox, so no single misclick does either:
  - **With Claude**: the same kind of session as reviews. To approve, it checks your comments were addressed, writes a short note
    and submits the approval once you agree. To request changes, it sums up your open comments (or asks you what to request when
    you left none) and submits the review once you agree on its text.
  - **Directly**: done at once through the API with your login, with no text (on GitHub, which wants one: *Changes requested: see
    my review comments.*). Else, and always for requesting changes on GitLab, which has no API call for it, Claude does it.
  - **Close the report** (off each time): once approved or requested, ends the pull request's finished Claude session and closes its
    tab. With Claude, once the new session starts. Greyed when there is no finished report; nothing closes on Cancel or a failure.
  Settings > Reviews > *Menu* puts them in the menu instead: **Approve** and **Request changes** are submenus, each *With Claude*
  or *Directly*.
- **Right-click > Ask Claude to review** opens an interactive Claude Code session that reviews the pull request and reports there.
  It is told to post, approve or change nothing unless you ask it to in that session. Settings > Reviews:
  - *Effort* (low to max, default high), passed as `--effort` to that session only: other Claude sessions keep theirs.
  - *What Claude should focus on*: text added to every review request.
  - *Open it in Claude Launcher*: when Claude Launcher runs and one of its projects is a clone of the repository (matched by git
    remote), the session opens as a tab of that project's Windows Terminal window, in that clone. Otherwise it opens in a new
    console (your default terminal), in that clone when one is known, else in PR Watch's data folder.
  - *Close the report when its pull request closes* (default off): once merged or declined, its finished session is ended and its tab
    closed. One that still works or waits for you stays open.
  While it runs, the row shows a spinning icon (yellow: Claude waits for you), then a green check when the review is done; PR
  Watch reads this from Claude Code's session list (`~\.claude\sessions`). Click the icon, or **Right-click > See agent report**,
  to bring its window or tab forward. **Right-click the green check > Close report** ends the session and closes its tab. The icon
  goes when the session ends.
- **Right-click > Ask Claude to fix the comments** (pull requests you wrote) opens the same kind of session, which works through the
  review comments: it checks out the branch in your clone (and stops to ask if the clone has uncommitted changes), investigates
  each open comment, fixes what needs fixing, runs the tests, and reports what it did per comment. It commits, pushes, replies to
  or resolves comments only when you ask it to in that session. Same effort, Claude Launcher and progress icon as reviews.
- **Right-click > Ask Claude to resolve conflicts** (pull requests you wrote that have conflicts) opens the same kind of session,
  whose first message is `Resolve conflicts blocking PR <url>`: it checks out the branch in your clone (asking first if the clone
  has uncommitted changes), merges the target branch in (asking first if the repository rebases instead), resolves each conflict
  keeping what both sides meant, runs the tests, commits the merge and reports per file. It pushes only when you ask.
- **Boards**: give a repository the Jira, Trello or other board its tickets move on (Settings > its **Board…** button). Every
  Claude session above is then also told to find the pull request's ticket there (from the branch name, title or description)
  and move it: back to work in progress when you request changes, back to review when the fixes are pushed, on past review when
  you approve; resolving conflicts leaves it. Approving or requesting changes *directly*, and **Merge to target branch**, then
  start a session that only moves it (after a merge: review to Testing, say). Claude moves it, not PR Watch: it learns the board's columns, transitions
  and rules first, through its MCP connector or API, else in the browser, and asks you when it can't tell. Without a board,
  nothing changes.
- **Right-click > Sync to target branch** (pull requests you wrote) merges the target branch into the pull request's branch and pushes
  it. Right-click the **Author** title to sync all of them, or **Drafts** under it to sync your drafts; you see the list first.
  - Pull requests with conflicts are skipped, and so are those already up to date.
  - Waterfalls go from the root to the tip: a pull request that targets another one's branch is synced after it.
  - GitHub does it through its API. GitLab's API only rebases, which rewrites the branch, and Bitbucket Cloud has no call for it: one
    Claude session gets the whole list, whatever the repositories, and works in temporary git worktrees, not in your folders.
- The arrow and number on a row: how many commits its branch is behind its target (Bitbucket: counted up to 500).
- **Right-click > Copy link**, or the chain button that shows when you point at a pull request, copies its link.
- The last pull request you acted on (opened, right-clicked, its report or comments read...) has an orange border, and the button
  you used on it is tinted. Remembered across restarts.
- **Right-click > Hide PR** moves a pull request to a *Hidden* subgroup at the bottom of its group, folded until you click it.
  **Right-click > Unhide** brings it back. Hidden pull requests are remembered across restarts.
- **Search** (Ctrl+F) filters by title, branch, repository, number, author or reviewer, case ignored. A space means OR
  (`fix login`: fix or login), a comma AND, which goes first (`fix,login sam`: fix and login, or sam). In `"double"` or
  `'single'` quotes spaces and commas are kept (`"fix login"`, as written). Esc or the cross clears.
- **Organisations**: repositories are grouped by the owner, group or workspace in their address (`github.com/acme/web`: acme; the
  same name on two sites is one organisation). With two or more, tabs above the search show *All* or one of them, each with the
  number of pull requests waiting for you there, and **Ctrl+Tab** goes to the next. The tab only filters the panel: every
  repository is still checked and pops up, whichever is shown, and popups name the organisation. In *All*, each row's
  repository starts with its organisation, in that organisation's color; Settings lists the repositories under each.
- Drafts go to a folded *Drafts* row at the bottom of their group, like *Hidden* (a hidden draft stays in *Hidden*).
- **Right-click > Mark ready for review** (your own drafts only) takes it out of draft. Through the API with your login, else Claude
  does it.
- **Right-click > Mute notifications** (pull requests nobody reviews yet) stops its no-reviewer popups, marked *Muted* on the row,
  until **Right-click > Unmute notifications**. Remembered across restarts.

## Icons

Pull requests you wrote:
- blinking green: approved, checks passed, no conflict. **Right-click > Merge to target branch** merges it (repository's merge method),
  retargets the open pull requests based on its branch, then deletes the branch (kept when it lives in a fork). With a board,
  Claude then moves its ticket (see *Boards*).
- green with a yellow core: approved, but checks are running or failed, or there are conflicts.
- yellow: no review yet. Red: changes requested.

Pull requests you review: white while your review is awaited, green once you approved, commented or requested changes (white again
when the author answers you).

A red warning sign under the icon: the pull request conflicts with its target branch (on yours, **Right-click > Ask Claude to
resolve conflicts**). Bitbucket is checked for conflicts on the pull requests you wrote only.

## Popups (Settings, each can be switched off; *Windows popups* switches them all)

- a pull request waiting for you had no activity for 30 minutes: one you wrote when it is your turn (changes requested,
  approved, or someone spoke after your last word), one you review while your review is awaited. Not while the other side has
  to act;
- someone commented, approved or requested changes on your pull request;
- the author replied to your review;
- someone else's pull request has no reviewer after 1 hour, 4 hours, 1 day, then once a day on weekdays at a random time between
  9:00 and 17:00 (never the same hour two days running, so it does not always land when you are away). Not for muted ones.

Drafts and hidden pull requests never raise a popup: they are muted by design.

At most one popup per pull request every 30 minutes; what happens meanwhile is told in the next one. Several at once are grouped.

## Access

Paste a repository's web address in Settings. PR Watch reads it:

1. through the site's API, with the first login that works, in this order: a token saved in Settings (encrypted for your Windows
   account with DPAPI), git's saved login for the host (what `git push` uses, asked with `git credential fill`, never prompting),
   the sign-in of `gh` (GitHub CLI) or `glab` (GitLab CLI). Git logins that come from SSH keys can't be used, and GitLab's Git
   Credential Manager login is limited to push and pull, so GitLab usually needs `glab` or a token (see *Tokens* below).
2. When that fails, the *Access* dialog says why and offers: sign in with `gh`/`glab` (installed with winget if missing), paste a
   token, or let Claude read it.
3. **Claude**: a hidden `claude -p` (Claude Code, model Sonnet) reads it through your MCP connectors, else `gh`/`glab`, else Claude
   in Chrome. It costs tokens, so it runs every 30 minutes (Settings) and only while you use the PC (input in the last 5 minutes).
   Merging also falls back to Claude when the token may not merge.

### Tokens

Only needed when none of your logins works. Make a *personal* token: project, group, repository and workspace tokens act as a
bot account, so PR Watch could not tell which pull requests are yours. PR Watch stores it encrypted for your Windows account. In
the *Access* dialog, *Open the token page* opens the right page, and *How to create one, step by step* walks you through it. A
token never grants more than your account has: merging also needs your account to be allowed to merge in that repository.

**GitHub**: Settings > Developer settings > Personal access tokens > Tokens (classic) > Generate new token (classic).
- Note: `PR Watch`. Expiration: your choice (GitHub emails you before it ends).
- Scopes: `repo` only (its sub-boxes tick with it). Leave every other scope empty.
- Organization with single sign-on: *Configure SSO* next to the token, then *Authorize*.
- Fine-grained token instead, if your organization requires one: Resource owner: the account or organization that owns the
  repositories. Repository access: the repositories you watch. Repository permissions: *Pull requests* Read and write, *Contents*
  Read and write (merge, delete the branch), *Commit statuses* Read-only, *Checks* Read-only (*Metadata* Read-only comes by
  itself). The organization may have to approve it before it works.

**GitLab** (gitlab.com or your own server): avatar > Edit profile > Personal access tokens > Add new token.
- Name: `PR Watch`. Expiration date: up to a year (your server may allow less).
- Scopes: `api` only. Leave every other scope empty. `read_api` alone would read but not merge.

**Bitbucket Cloud**: Atlassian account settings > Security > Create and manage API tokens > *Create API token with scopes*
(not the plain *Create API token*).
- Name: `PR Watch`. Expiry: up to a year. App: *Bitbucket*.
- Scopes, these five only:
  - `read:user:bitbucket`: who you are
  - `read:repository:bitbucket`: checks and conflicts
  - `write:repository:bitbucket`: delete the branch after a merge
  - `read:pullrequest:bitbucket`: pull requests and comments
  - `write:pullrequest:bitbucket`: merge and retarget
- Enter it in PR Watch with the email of your Atlassian account: Bitbucket's API takes the two together.

Checks run every 15 minutes through the API (Settings; *Check automatically* turns them off). *Refresh now* in the footer, the
refresh button in the header, F5 or the tray menu's *Check now* check every repository at once.

Closing the window asks whether to quit or keep PR Watch running in the background (tray icon, checks and popups go on). Only
one PR Watch runs at a time: starting it again brings the running one forward instead.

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

## Limits (0.7.0)

- Bitbucket Server / Data Center is not read through its API (Claude can read it).
- First 50 open pull requests per GitHub repository, 100 per GitLab project.
- GitHub team review requests do not count as yours.
