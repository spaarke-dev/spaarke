# Owner steps

Steps only the owner can take. Checked against the official documentation on 2026-12-23; re-read the linked page before any step marked "verify".

## 1. Auto mode (about 10 minutes)

A session must not change its own permission settings, so this is yours. Project settings cannot turn auto mode on; it is read only from your user settings.

1. Back up the file. It is about 197 KB, so edit it by hand and do not rewrite it through a tool.

   ```powershell
   Copy-Item "$env:USERPROFILE\.claude\settings.json" "$env:USERPROFILE\.claude\settings.json.bak-2026-12-23"
   ```

2. Open `%USERPROFILE%\.claude\settings.json`. Inside the existing `"permissions": { ... }` object add one line:

   ```json
   "defaultMode": "auto",
   ```

3. At the top level (next to `"permissions"`) add:

   ```json
   "autoMode": {
     "environment": [
       "$defaults",
       "Solo developer on a personal machine. The repository is spaarke-dev/spaarke on GitHub; master is protected by a ruleset with required checks and pull requests.",
       "Non-production: Azure resource group rg-spaarke-dev (App Service spaarke-bff-dev) and the Dataverse environment spaarkedev1. Production: rg-spaarke-platform-prod, api.spaarke.com, spaarke-prod, and any rg-spaarke-<customer>-<env> group."
     ],
     "allow": [
       "$defaults",
       "Turning on auto-merge for a pull request in spaarke-dev/spaarke is allowed once its checks are green.",
       "Deploying to spaarke-bff-dev or spaarkedev1 is allowed: they are the shared development environment."
     ]
   },
   ```

   Keep `"$defaults"` in every list; without it the built-in blocks (production deploys, force pushes) are dropped. Verify the key names at `https://code.claude.com/docs/en/auto-mode-config`.

4. New sessions start in auto mode. Running sessions keep the mode you set on them.
5. Keep every session in the same mode. A session in bypass mode holds messages from other sessions for a dialog the Desktop app cannot show, and drops them after five minutes.
6. When auto mode blocks something it should not, name the exact action in your next message to that session. The Desktop app has no "recently blocked" list.

## 2. The two audits (about 15 minutes)

**`/doctor prompt-audit`** (needs Claude Code 2.1.283 or later)

1. Open a Code-tab session in the main checkout, `C:\code_files\spaarke`.
2. Type `/doctor prompt-audit`.
3. It reports instructions written for older models, contradictions and dead references, with proposed edits. It changes nothing by itself.
4. Ask that session: "Write this report to `projects/claude-code-autonomy-r1/notes/prompt-audit-2026-12.md`."

**`/skill-doctor`** (needs 2.1.252 or later; run it in a terminal, not the Desktop app)

```powershell
claude --version
```

```powershell
claude update
```

```powershell
cd C:\code_files\spaarke; claude -p "/skill-doctor" > "$env:USERPROFILE\skill-doctor.txt"
```

The `claude` on your `PATH` was an old npm install (2.1.6) in October. If `claude update` does not bring it past 2.1.252, install the current one with `irm https://claude.ai/install.ps1 | iex`, open a new terminal and run `claude` once to sign in. The Desktop app and the terminal version update separately.

Then tell this session where the two files are.

## 3. Claude Code Projects access

1. In the Desktop app's Code tab (or at `claude.ai/code`), look in the sidebar for **Projects**, including under **More**. If you see **New project**, you have access.
2. If not, join the waitlist: `https://claude.com/form/projects`. The wait time is not published.
3. Install the Claude GitHub App on the repository: `https://github.com/apps/claude`. Check it at `github.com/settings/installations`.
4. For local threads later (plan step 6): Desktop **Settings > Code**, set **Use Remote Control from your phone and other devices** to **Continue and start new sessions**; add the repository folder under **Folders**; set **Keep computer awake for Claude Code** to **While Remote Control is on**. Needs Claude Code 2.1.302 or later (`/status` shows the version).

## 4. Merge queue: a GitHub organization, not a plan change

Changing your personal GitHub plan does not help. The merge queue exists only for repositories owned by an organization; for a public repository a free organization is enough.

What you gain: the merge queue (each pull request is tested on top of the latest master before it lands, so two changes that pass alone cannot break master together); roles below admin for automation accounts; organization-owned project boards and apps.

What it does not give: Claude Approvals, PR Steward and hosted Code Review need a Claude Team or Enterprise plan, not a GitHub organization.

What it costs: a one-time migration.

| Item | After transfer |
|---|---|
| Issues, pull requests, releases, stars | Move |
| Webhooks, Actions secrets, deploy keys | Stay with the repository |
| Rulesets, Actions variables, environments | Not documented one by one: check each |
| GitHub App installs (Claude and others) | Reinstall on the organization |
| Old URLs and git remotes | Redirect; update each worktree with `git remote set-url origin <new url>`. Never recreate the old repository name |
| Your project board (portfolio, board #2) | Does not move. A copy keeps views and fields but not items |
| Azure sign-in from GitHub Actions (OIDC) | **Will break.** The subject claim changes to a new format after a transfer; every Azure federated credential must be updated before the next deploy |

Order:

1. Try it on a throwaway public repository first: transfer it, then check app installs, variables, environments and the Azure subject claim.
2. Create the organization: profile picture > **Settings > Organizations > New organization**, Free.
3. Pause sessions and merges. Record the ruleset, secret names, environments and Azure federated credentials.
4. Repository **Settings > Danger Zone > Transfer**.
5. Update Azure federated credentials, reinstall apps, rebuild the board, update remotes.
6. Add `merge_group:` to the triggers of every workflow that supplies a required check, merge that, then in **Settings > Rulesets** edit the master ruleset and select **Require merge queue**.

Given the Azure and board work, this is worth doing only if master breaks from combined merges often enough to matter. A session can prepare steps 3, 5 (the scriptable parts) and 6 when you decide.
