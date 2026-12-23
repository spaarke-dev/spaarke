# Official built-in Claude Code features for multi-session and multi-agent work (state of docs: 22 December 2026)

Source base: code.claude.com/docs (index: https://code.claude.com/docs/llms.txt), plus the launch post https://claude.com/blog/projects-redesigned. All pages fetched 2026-12-22.

Reliability note for the report writer: most pages were read as raw Markdown (quotes are verbatim). Three were read only through a summarising fetch and are marked **[summarised fetch]**: `desktop.md` (first 100,000 of 158,823 characters), `agent-view.md` (first 100,000 characters; the Limitations section and version history were read raw), and `sub-agents.md` (first 100,000 of 113,893 characters). Treat quoted strings from those three as probably-verbatim but re-check before publishing a quote.

---

## 1. Claude Projects on claude.ai/code (coordinator + threads)

### Takeaway
Projects is the only built-in feature in which Claude itself starts, tracks and reports on many whole sessions over days or weeks; it is a public beta, cloud-first (each thread is a cloud session on its own branch and PR), and can run an individual thread on the user's machine through Remote Control. It is documented as GitHub.com-only for code, single-user, and it does not load a repository's `.claude/settings.json` hooks, permission rules, `env`, or `.mcp.json` in cloud threads.

### Cited Findings

**What it is / what Anthropic says it is for**
- "A project is one ongoing conversation where Claude coordinates a stream of related work for you. You tell it what needs doing and it starts a thread for each task." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- "A project is worth creating when the work has a goal that outlasts one session and keeps producing tasks." Listed fits: "One goal across many repositories", "An area you keep feeding", "A build or migration bigger than a session", "Work that isn't code". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- "Several Claude Code features let more than one session work at the same time, so running work in parallel is not by itself what a project is for. In a project, Claude starts and tracks the sessions instead of you, and each one starts from the same instructions." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Comparison-table recommendation: use Projects when "The work spans many tasks over days or weeks, should keep running when your machine is off, and you'd rather describe it once than dispatch and track each session". — [Run agents in parallel](https://code.claude.com/docs/en/agents.md)
- Launch post dated September 17, 2026: projects are "designed for long-running or agentic workflows"; they have "threads that do the work and a coordinator that directs them". At launch, threads ran in the cloud only and running on the user's machine was "coming very soon" (now shipped, see below). — [Projects redesigned](https://claude.com/blog/projects-redesigned) (read via summarising fetch)

**Coordinator**
- "The project conversation: one long-running session where Claude acts as the Project coordinator. In that role, Claude takes what you send, decides what becomes a thread, and keeps track of every thread it started. It sees what threads report back, not every step they take." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Routing: "A quick question usually gets an answer in the conversation. New work goes to a new thread or to a thread already working in that area... Several unrelated tasks in one message become separate threads." Claude may instead propose a **Suggested threads** list. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- The coordinator's context: "the conversation works from recent messages, recent threads, and project memory rather than its full history." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Coordinator and thread models are set separately in **Project settings > General** (**Coordinator**; **Threads** = model and effort for new threads). — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Behavioural tuning is by instruction, not enforced: e.g. "Run at most two threads at a time"; "They're instructions Claude keeps to, not enforced settings, so a thread limit you give this way isn't a hard cap." — [Projects](https://code.claude.com/docs/en/claude-projects.md)

**Threads**
- "Threads: the workers. Each is a separate session with its own context window that does one piece of work and reports back to the conversation when it finishes. A cloud thread works on its own branch and opens a pull request when the work calls for one." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- "Each one is a cloud session unless you let Claude run it on your computer. Cloud threads keep going after you close your laptop." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- A cloud thread starts with: the project's repositories and files, instructions and memory; each repository's `CLAUDE.md`, "but not the repositories' `.mcp.json` servers or `.claude/settings.json` hooks, permission rules, and `env`"; the claude.ai account's connectors; and a cloud environment. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Repository pickup table: `CLAUDE.md`, `.claude/CLAUDE.md`, `.claude/rules/` at repo root are loaded ("Path-specific rules don't load at the start"); skills, agents and commands under `.claude/` are loaded (except threads started before October 1, 2026, and self-hosted environments); MCP servers in `.mcp.json` "Not loaded"; permission rules "Not applied"; hooks "Not run. To use your hooks, run the thread as a Remote Control session"; `env` "Not applied". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- "Cloud threads don't pick up anything from the Claude Code setup on your own machine." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Permissions: "Threads run in auto mode when it's available". A thread waiting on approval must be answered inside the thread: "If you tell Claude in the project conversation to proceed, the thread keeps waiting." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- A thread "can still use subagents for its own side tasks". — [Projects](https://code.claude.com/docs/en/claude-projects.md)

**Relation to local Desktop sessions and Remote Control**
- "Local sessions and agent view: a session you start yourself in your terminal or IDE stays outside your projects, though you can bring its work into one." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Run a thread locally: "ask Claude to run its thread on your computer. When Claude starts it as a Remote Control session, that thread is a Claude Code session in a folder on your computer." Such a thread "Works with the files, tools, MCP servers, and Claude Code settings on that machine, including its hooks and permission rules", "Starts with the project's instructions, but not with its memory files loaded", and "Runs only while that computer is awake with Remote Control turned on". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Setup for local threads (needs Claude Code v2.1.302 or later on that computer): in the desktop app set the Remote Control dropdown to **Continue and start new sessions** or **Only start new sessions** and add the folder to the **Folders** list ("Threads can run on this computer while the app is open"); or in a terminal run `claude remote-control` in the folder ("add `--spawn worktree` to give each thread there its own worktree"). — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- In the conversation: choose **Work locally** from the **+** menu, or **Work in a local folder** in the desktop app. For folders outside **Folders Claude can use without asking**, Claude shows an **Allow Claude to work in a folder on your computer** card with a per-folder **Worktree** option. "Two threads working in one folder at the same time can overwrite each other's changes." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- "The thread pauses while that computer is asleep, and stops if the desktop app or `claude remote-control` quits." Desktop setting: **Keep computer awake for Claude Code** = **While Remote Control is on**. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Bringing an existing session in: **Continue in project** / **Move to project** in a session's sidebar menu. "A session on your own machine gets the same sidebar menu at claude.ai/code once you connect it through Remote Control." Blocked when **Require trusted devices** was on at connect time. On Team and Enterprise there is no **Continue in project**; **Move to project** "isn't available on Enterprise plans". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Moving a local Desktop session: "What moves: your messages... Claude's replies, and details such as the session's title, folder path, remote host, and tool names." "What doesn't move: tool output and the folder's code and text files." The original is archived. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Project-to-project messaging: "Claude in one project can message Claude in another of your projects... available on Pro, Max, and Ultra plans." First send asks **Allow once** / **Always allow** / **Deny**; setting **Let this project and other projects message each other** (on by default). — [Projects](https://code.claude.com/docs/en/claude-projects.md)

**Standing context**
- Project memory: "Notes Claude keeps about the project... stored as files. Every cloud thread reads the index file `MEMORY.md` when it starts". "Project memory is separate from the auto memory of your local sessions." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Project instructions: "Text sent to each new thread and to Claude in the project conversation, up to 16,000 characters." Changes "reach new threads, not threads already running." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Files: "up to 1,000 files and 2 GB at a time, with a single file up to 480 MB"; "A project holds up to 10 folders and Google Drive folders combined". Uploads are copies. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Setup card: on a first project Claude "may" start one exploring thread and "Post **Setup recommendations**: repositories to add and scheduled tasks to create", confirmed with **Update setup**. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Scheduled work: "when you ask for scheduled work in a project, Claude creates a cloud scheduled task that runs as threads in that project and appears in its **Scheduled tasks** view." — [Projects](https://code.claude.com/docs/en/claude-projects.md)

**PRs and merges**
- Default cloud-thread behaviour: "works on a new branch, started from the repository's default branch"; "opens one [a PR] when you ask, and can open one on its own for a bug fix or another concrete change"; then "watches the pull request with auto-fix turned on, whether or not auto-fix is on for your other cloud sessions. It pushes fixes when CI fails, addresses review comments, and replies in the thread when checks pass and the pull request is ready for you." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Overview pane groups: **Ready for review**, **Waiting on you**, **Working**, **Landing** ("Threads whose pull request is queued to merge, or approved with auto-merge on"), **Idle**, **Resolved** (by you, by Claude "once you've taken the last step, such as merging its pull request, or automatically after a week with no activity"). — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- The example project instructions include "Don't merge, force-push, or change CI configuration without asking me in the thread." (an example the user writes, not a built-in guard). — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Launch post: overlapping code changes between threads "are handled through normal merge conflict resolution". — [Projects redesigned](https://claude.com/blog/projects-redesigned) (summarising fetch)

**Plans, cost, limits**
- "Projects are in public beta on Pro, Max, Ultra, Team, and Enterprise plans." Pro/Max/Ultra: gradual rollout with a waitlist. Team/Enterprise: an Owner turns on **Cloud sessions**, **Chat and Cowork unified**, and **Project coordinator**, in that order. Not available with HIPAA, Zero Data Retention, CMEK, or some custom data retention settings; Enterprise seats must be other than **Lite**. — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Code prerequisite: "your code is on github.com rather than GitHub Enterprise Server, GitLab, or Bitbucket. Your connected GitHub account has push access to the repository, and the Claude GitHub App is installed on it." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Cost: "A project uses your plan faster than a single session does." "Running threads: each is a full session, and several can run at once." "The conversation: Claude uses tokens of its own reading what threads report". "Threads watching a pull request: an idle thread wakes up and uses your plan again when CI fails or a review comment arrives". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- At a usage limit a thread "waits and by default continues on its own when the limit resets" (setting **Continue threads automatically when usage limits reset**, on by default). — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Limitations: projects "aren't available in the terminal CLI, the VS Code extension, or the JetBrains plugin"; "A project belongs to one user. You can't share a project"; "A thread belongs to one project. You can't move or copy a thread to another project"; "You can't merge two projects into one"; a cloud sandbox that can't resume continues "from a fresh clone, so uncommitted changes can be lost". — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- When something else fits better: "Work where every task needs your machine: a local database, a device emulator, or an API behind your VPN. Use a local session, or agent view to run several at once." — [Projects](https://code.claude.com/docs/en/claude-projects.md)

### Inferences
- For a workflow whose value depends on repository hooks, permission rules, `env` and `.mcp.json` servers, cloud threads lose all four; only Remote Control (local) threads keep them, and those depend on the Desktop app or `claude remote-control` staying up and the machine staying awake.
- Projects coordinates threads it started itself. Pre-existing local worktree sessions stay "outside your projects" unless moved in (which copies messages and archives the original) — so Projects is not a supervisor for an existing fleet of local sessions.
- Local threads do not get project memory loaded at start, so cross-thread memory is weaker for local threads than for cloud threads.
- No numeric thread cap is documented; the practical cap is plan usage.

### Gaps
- **`/send-to-project`: not found in official docs.** A docs-site search (https://code.claude.com/docs/.well-known/search) for the command returned no page mentioning it; the documented routes from a local session into a project are **Move to project**, **Continue in project** (via Remote Control), or pushing the branch and telling the coordinator.
- No documented maximum number of threads, projects, or concurrent local threads per machine (the Remote Control server default `--capacity` of 32 is the nearest documented number; see §2).
- No documented per-project pricing; billing is plan usage plus optional usage credits. The Help Center article on Team/Enterprise billing (https://support.claude.com/en/articles/18672918-turn-on-the-new-version-of-projects-for-your-team-or-enterprise-organization) was not fetched.
- Whether a coordinator can merge PRs itself is not stated; docs only describe threads reporting readiness and the **Landing** group.

---

## 2. Claude Desktop Code tab: parallel sessions, sessions starting sessions, worktrees, PR monitoring, Remote Control, scheduled tasks, cloud and SSH

### Takeaway
The Desktop Code tab supports many parallel sessions with an optional per-session worktree, split view, PR monitoring with Auto-fix and "Merge when ready", auto-archive, local scheduled tasks, cloud/SSH/WSL sessions and Remote Control. A Desktop session's Claude can see, open, start and message other Desktop sessions, but the docs frame this as navigation and hand-off, and point to Projects for anything where "Claude starts and tracks the sessions for you".

### Cited Findings
(All `desktop.md` items below are **[summarised fetch]** unless another page is cited.)

- Parallel sessions: "Click **+ New** in the sidebar, or press **Cmd+N** on macOS or **Ctrl+N** on Windows, to work on multiple tasks in parallel." Split view via **Open in > Split view**; own window via **Open in > New window**. — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Worktrees: "turn on **Worktree** before you start a session to run it in its own Git worktree." By default "**Worktree** is off and Claude works in the project folder itself." "Worktrees are stored in `<project-root>/.claude/worktrees/` by default"; **Worktree location** and a branch prefix are in **Settings > Code** / **Settings > Claude Code**; `.worktreeinclude` copies gitignored files. — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Desktop worktree sessions read project configuration from the main checkout: "Claude Code reads project configuration such as settings, hooks, skills, agents, commands, and `.mcp.json` servers from the main checkout's root. Hook commands run in that root, and `${CLAUDE_PROJECT_DIR}` points at it... `CLAUDE.md` files and `.claude/rules/` still load from the worktree." — [Worktrees](https://code.claude.com/docs/en/worktrees.md) (raw)
- Auto-archive: setting "**Auto-archive sessions after PR merge or close**". "Cloud sessions and sessions that are still running don't archive themselves." Archived local worktrees: "Desktop removes both about 30 days after the session is archived or you last open it, whichever is later." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Sessions started from a session: suggested tasks offer **Start session**, **Start all**, or **Do it here**; the new session "uses this session's environment by default and appears under this session in the sidebar." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- What a Desktop session's Claude can see: only desktop-run local, SSH and WSL sessions, not cloud, CLI or VS Code sessions; it "sees the 20 most recently active sessions" by default and never lists the session being asked from. Claude can open another session in split view (requires Claude Desktop v8.23656.0 or later); disable with `"mcp__ccd_window__open_session_in"` in `permissions.deny`. — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Messaging from Desktop: Claude Code "quotes each incoming message and attributes it to the session that sent it"; "If the receiving session is mid-task, Claude Code holds the message and Claude reads it once the current work finishes"; "Claude can't deliver to an archived session"; `crossSessionInbound` = `refuse` in the receiver drops messages from this surface. Archiving another session shows an approval card "except in Auto mode and Bypass permissions mode." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Desktop's own pointer for many sessions: use a **project** for "many cloud sessions," where "Claude starts and tracks the sessions for you." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- PR monitoring: open PRs appear in the session's **Changes** card with CI status. **Auto-fix**: Claude "addresses new review comments that someone other than you leaves" (commenter must "have push access to the repository or be a GitHub App"). **Merge when ready** "turns on GitHub's auto-merge for the PR"; Desktop "requests a squash merge unless the repository disallows squash merging or the base branch uses a merge queue." "PR monitoring requires the GitHub CLI (`gh`) to be installed and authenticated." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Remote Control dropdown **Use Remote Control from your phone and other devices**: **Off**, **Only continue existing sessions**, **Only start new sessions**, **Continue and start new sessions**. Machine-wide off: `disableRemoteControl: true` in `~/.claude/settings.json`. — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Remote Control server mode: `claude remote-control`; `--spawn <mode>` = `same-dir` ("sessions share one copy of your files, so their edits can conflict"), `worktree` ("each on-demand session gets its own git worktree"), or `session` (single-session); "`--capacity <N>` Maximum number of concurrent sessions. Default is 32." Plans: "available on Pro, Max, Ultra, Team, and Enterprise plans. API keys are not supported. On Team and Enterprise, an Owner must first enable the Remote Control toggle". Limitation: "One remote session per interactive process: outside of server mode, each Claude Code instance supports one remote session at a time." — [Remote Control](https://code.claude.com/docs/en/remote-control.md) (raw)
- Cloud sessions from Desktop: "Cloud sessions run on Anthropic-managed infrastructure by default and continue even if you close the app or shut down your computer"; usage "counts toward your subscription plan limits with no separate compute charges." **Continue in cloud** moves a local session (conversation carried as a summary); "You can't move a session that runs over SSH or in WSL this way." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Cloud sessions generally: `claude --cloud "<task>"` creates a new cloud session ("each `--cloud` command creates its own cloud session that runs independently"); `claude -p "msg" --cloud <session-id>` queues a follow-up message; `claude --teleport` pulls a cloud session into the terminal; CLI hand-off is one-way ("you can't push an existing terminal session to the cloud"). "Rate limits: cloud sessions share rate limits with all other Claude and Claude Code usage within your account. Running multiple tasks in parallel consumes more rate limits proportionately." — [Claude Code in the cloud](https://code.claude.com/docs/en/claude-code-on-the-web.md) (raw extracts)
- Cloud Auto-fix: "Claude can watch a pull request and automatically respond to CI failures and review comments." Needs the Claude GitHub App. `/autofix-pr` from a terminal "spawns a cloud session, and turns on auto-fix in one step". "GitHub does not emit a webhook when the base branch advances and creates a merge conflict, so auto-fix can't react to conflicts on its own." "In a repository where PR Steward works on your pull requests, the **Auto-fix** toggle is unavailable." — [Claude Code in the cloud](https://code.claude.com/docs/en/claude-code-on-the-web.md)
- SSH sessions: a task can keep running while Desktop is disconnected, but "with a Claude account it can stop when its sign-in expires." — [Desktop](https://code.claude.com/docs/en/desktop.md)
- Desktop scheduled tasks (local): "Scheduled tasks start a new session automatically at a time and frequency you choose." "Tasks only run while the desktop app is running and your computer is awake." Per-task **Worktree** checkbox and permission mode. Missed runs: "Desktop starts exactly one catch-up run for the most recently missed time" within seven days. Forms reject schedules more frequent than once per hour; "Claude isn't held to the once-per-hour limit". Prompt stored at `~/.claude/scheduled-tasks/<task-name>/SKILL.md`. Skipped-run reasons include "the previous run was still in progress, or other scheduled tasks were already running." — [Desktop scheduled tasks](https://code.claude.com/docs/en/desktop-scheduled-tasks.md) (raw)
- The Code tab bundles its own Claude Code: "the **Code** tab runs its own copy of Claude Code, which has its own version number... it can differ from the `claude` command in your terminal". — [Desktop](https://code.claude.com/docs/en/desktop.md) (raw, second half)
- Windows notes: "On Windows, Desktop doesn't read PowerShell profiles"; "On Windows, if you create a managed settings file, users also lose WSL sessions until you allow them." — [Desktop](https://code.claude.com/docs/en/desktop.md)

### Inferences
- Desktop gives the mechanics (start, open, message, archive other sessions) but no documented supervisory loop: nothing in the Desktop page describes one session monitoring others' progress to completion. The documented supervisor is the Project coordinator.
- Because Desktop worktree sessions run hooks from the main checkout root with `${CLAUDE_PROJECT_DIR}` pointing there, hooks that need the worktree path must read `cwd` from hook input.
- The "20 most recently active sessions" default is a listing default, not a session cap; with 10+ sessions it is still enough, but archived sessions are skipped.

### Gaps
- "Linked sessions" as a named feature: not found in official docs (the documented behaviour is a started session that "appears under this session in the sidebar").
- No documented limit on the number of parallel Desktop sessions.
- The remaining ~58,000 characters of `desktop.md` were only partly read (enterprise configuration, version sections); details on session groups/sections in the sidebar were not extracted.
- Exact wording of a Desktop "auto-merge" control beyond **Merge when ready** not confirmed raw.

---

## 3. Cross-session messaging (`SendMessage` / `ListAgents`)

### Takeaway
Cross-session messaging is on by default for sessions that meet the version requirement; it passes plain-text messages between a user's own sessions on one machine (local socket / Windows named pipe, never via Anthropic), across machines and to cloud sessions (via Anthropic, needs Remote Control). It is explicitly positioned as peer notification, not delegation of authority: a message "never counts as your consent".

### Cited Findings
- Requirements: "v2.1.224 or later on macOS and Linux, including Linux inside WSL 2. On native Windows, it requires Claude Code v2.1.234 or later. When a session meets the requirements, messaging is on with nothing to enable." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Use cases named by Anthropic: "Hand over a finding", "**Coordinate parallel worktrees**: when sessions work the same repository in separate worktrees, Claude can tell the other sessions what landed", "Get status from long-running work", "Message across machines". — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Mechanism: "Claude discovers the target with `ListAgents` and sends with `SendMessage`". User-facing listing: `/list-agents` (alias `/peers`). `@name` mentions of sessions need v2.1.232+. — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Delivery: "The receiving Claude reads the message between tool calls during an active turn. When the receiving session is idle, Claude Code starts a new turn with the message." Delivered messages count "toward usage like a prompt you type." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Transport: on this machine "Over a per-session socket on macOS and Linux, or a per-session named pipe on native Windows, never through Anthropic servers"; other machine "Through Anthropic servers, arriving over that machine's Remote Control connection"; cloud "Through Anthropic servers, straight to the cloud session". "A session inside WSL 2 and a native Windows session on the same computer can't reach each other". — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Cloud sessions cannot reply: "A cloud session... can't use `SendMessage` to answer a message from another machine". — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Trust limits on receipt: "It can't approve anything: a message from another session never counts as your consent"; "Commands don't run: a command in the message's text, such as `/compact`, arrives as plain text"; "Permission prompts still fire". Sender side: "Claude is instructed never to ask another session for an action that was denied or blocked in its own session". — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- `crossSessionInbound`: `accept` ("delivers each message to Claude"), `hold` ("shows a notice for each message and doesn't deliver it"), `refuse` ("drops each message without delivering it"). Also selectable in `/config` row **Messages from your other sessions** (v2.1.232+). — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Default when no value is set (permission-mode gating): sessions that bypass permission prompts form one class, all others the other ("auto, `acceptEdits`, and `dontAsk` count as prompting"). "The receiving session prompts for permissions: Claude Code delivers each message. It holds one for your approval only when the sending session identifies itself as bypassing permission prompts." "The receiving session bypasses permission prompts: Claude Code holds each message for your approval. It delivers one only when the sending session identifies itself as also bypassing." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Desktop caveat: "The Desktop app can't show the approval dialog, so a held message waits until the `dialogExpiry` deadline" (default five minutes, then dropped). "Claude Code holds at most 100 messages, and past that drops the oldest." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- `isolatePeerMachines: true`: "asks for your approval before Claude's message to a session beyond this machine leaves, even in `bypassPermissions` mode"; "A `true` from any settings scope applies, so a checked-in project file can turn the requirement on but not off." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Turning off: `crossSessionInbound: "refuse"` for receiving; permission deny rules `SendMessage` and `ListAgents` for sending/listing — but "Denying `SendMessage` also removes messaging to subagents and agent-team teammates, since the same tool serves both." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Idle notification: `SendMessage` input `notify_when_idle` (v2.1.236+ in both sessions) sends one notice when a same-machine session "next goes idle or exits"; subscription dropped after 12 hours; "Only the Claude in your main conversation can subscribe, and only to your sessions on this machine." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Headless: "Claude Code binds an inbox socket for a `claude -p` session like an interactive one"; not in bare mode. "To let a `-p` worker take messages unattended, start it with `crossSessionInbound` set to `accept` in its `--settings` value." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Scripts can post to a session's own inbox via `CLAUDE_CODE_MESSAGING_SOCKET` and `CLAUDE_CODE_MESSAGING_TOKEN`; on native Windows the auth line `{"type":"auth","token":"<token>"}` is required. — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Limits: "Plain text only"; same-machine size cap "about a million characters"; bursts refused at sender; "queues at most 50 accepted messages"; "two sessions that answer each other slowly enough not to be throttled can exchange thousands of messages without a prompt from you, and each delivered message counts toward usage"; long exchanges can pause with `Not delivered: this session keeps answering other sessions`. — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Beyond-machine discovery requires a claude.ai sign-in and Remote Control; not available "with an API key or on Amazon Bedrock..." — [Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)
- Auto mode: the classifier "treats an approval claim relayed from another agent as untrusted input" and "reviews `SendMessage` messages before Claude Code delivers them". — [Agent teams](https://code.claude.com/docs/en/agent-teams.md)

### Inferences
- With the default gating, a fleet of auto-mode sessions (auto counts as "prompting") exchange messages freely; a `bypassPermissions` receiver holds messages from non-bypass senders, and in the Desktop app a held message is silently dropped after `dialogExpiry` (five minutes) because no approval dialog can be shown. A mixed-mode fleet on Desktop therefore needs an explicit `crossSessionInbound` value or `dialogExpiry: "never"`.
- Messaging is advisory by design: it cannot grant permission, run commands, or transfer context. It can notify and request, which is enough for "what landed" coordination between worktrees but not for a supervisor to approve work on the user's behalf.
- The slow-loop limitation is a real cost risk for unattended peer-to-peer coordination.

### Gaps
- Exact precedence rules for `crossSessionInbound` across settings scopes are on the settings reference page (https://code.claude.com/docs/en/settings-reference#crosssessioninbound), not fetched.
- No documented way for a Desktop session to message a CLI or VS Code session via the Desktop session-management tools (Desktop page says Claude there sees only desktop-run sessions); whether `ListAgents` in a Desktop session lists CLI sessions on the same machine was not confirmed.

---

## 4. Agent teams, subagents, background sessions (agent view), dynamic workflows, `/goal`, `/loop`, scheduled tasks, `/ship`, `/steward`, Claude Ship, headless and Agent SDK

### Takeaway
Anthropic's own comparison lists five ways to run work in parallel (subagents, agent view, agent teams, projects, dynamic workflows) and distinguishes them by who holds the plan: Claude turn by turn (subagents, teams), the user (agent view), a script (workflows), or a coordinator Claude over days (projects). Agent teams remain experimental and off by default; workflows have hard runtime caps; `/ship`/`/steward` watches never merge and do not run in background sessions.

### Cited Findings

**The official comparison** — [Run agents in parallel](https://code.claude.com/docs/en/agents.md)
- Subagents: "Delegated workers inside one session that do a side task in their own context and return a summary". Use when "A side task would flood your main conversation with search results, logs, or file contents you won't reference again".
- Agent view: "One screen to dispatch and monitor sessions running in the background, opened with `claude agents`. Research preview". Use when "You have several independent tasks and want to hand them off, check status at a glance, and step in only when one needs you".
- Agent teams: "Multiple coordinated sessions with a shared task list and inter-agent messaging, managed by a lead. Experimental and disabled by default". Use when "You want Claude to split a project into pieces, assign them, and keep the workers in sync".
- Dynamic workflows: "A script that runs many subagents and cross-checks their results". Use when "A job outgrows a handful of subagents, or you want findings verified against each other".
- "Who coordinates the work?" — Claude inside one conversation: subagents; "You hand off independent tasks and check back later": agent view; "Claude plans, assigns, and supervises a group of workers": agent teams; "A script holds the plan instead of Claude's turn-by-turn judgment": dynamic workflows.
- `/batch`: "a skill that has Claude split one large change into 5 to 30 worktree-isolated subagents."
- "Running several sessions or subagents at once multiplies token usage."

**Subagents** — [Subagents](https://code.claude.com/docs/en/sub-agents.md) **[summarised fetch]**
- Definitions live in `--agents` (session), `.claude/agents/` (project), `~/.claude/agents/` (user), plugin `agents/`, managed settings.
- Model order: per-invocation parameter, definition `model`, `CLAUDE_CODE_SUBAGENT_MODEL`, parent model; `CLAUDE_CODE_SUBAGENT_MODEL_FORCE=1` overrides.
- Subagents spawned from the main conversation start in the background by default.
- Nesting: up to three layers deep by default (`CLAUDE_CODE_MAX_SUBAGENT_SPAWN_DEPTH`). Concurrency cap: 64 with more than 4 GB of memory, 32 otherwise (`CLAUDE_CODE_MAX_CONCURRENT_SUBAGENTS`).
- Completed subagents can be resumed through `SendMessage` by agent ID or name.
- Forked subagent: `/subtask` (inherits full conversation context); `/fork` copies the whole session into a new background session. — [Run agents in parallel](https://code.claude.com/docs/en/agents.md) (raw)
- `isolation: worktree` frontmatter gives a subagent its own worktree. — [Worktrees](https://code.claude.com/docs/en/worktrees.md) (raw)

**Agent view / background sessions** — [Agent view](https://code.claude.com/docs/en/agent-view.md) **[summarised fetch, except Limitations raw]**
- "Agent view, opened with `claude agents`, is one screen for all your background sessions". Research preview; introduced v2.1.139.
- Dispatch: prompt in agent view; `claude --bg "<task>"`; `/background` (`/bg`); `/fork`. Management: `claude attach`, `claude logs`, `claude stop`, `claude respawn`, `claude rm`, `claude daemon status|logs|stop`.
- A supervisor background service keeps sessions running; idle sessions unattached "for an hour or more" can have their process stopped (conversation stays on disk).
- Isolation: "Before editing files, Claude moves the session into an isolated git worktree under `.claude/worktrees/`"; disable with `worktree.bgIsolation` = `"none"`.
- From v2.1.198: "A background session that isolated its work in a worktree commits, pushes its own isolated branch, never `main` or `master`, and opens a draft pull request when it finishes instead of asking first." (raw, version history)
- Limitations (raw): "**Rate limits apply**: background sessions consume your subscription usage the same as interactive sessions, so running ten agents in parallel uses quota roughly ten times as fast as running one." "**Sessions are local**: background sessions run on your machine. They are preserved across sleep but stop if the machine shuts down."
- Turn off: `disableAgentView: true` or `CLAUDE_CODE_DISABLE_AGENT_VIEW`.
- Projects page on agent view: "a screen for tracking several local sessions side by side, and you still start each one and give it its task yourself." — [Projects](https://code.claude.com/docs/en/claude-projects.md)

**Agent teams** — [Agent teams](https://code.claude.com/docs/en/agent-teams.md) (raw)
- "Agent teams are experimental and disabled by default. Enable them by setting `CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS=1`".
- "One session acts as the team lead, coordinating work, assigning tasks, and synthesizing results. Teammates work independently, each in its own context window, and communicate directly with each other."
- Best for "Research and review", "New modules or features", "Debugging with competing hypotheses", "Cross-layer coordination". "For sequential tasks, same-file edits, or work with many dependencies, a single session or subagents are more effective."
- Size: "There's no hard limit on the number of teammates"; "Start with 3-5 teammates for most workflows"; "Having 5-6 tasks per teammate keeps everyone productive"; "Three focused teammates often outperform five scattered ones."
- Cost: "Agent teams use significantly more tokens than a single session... token usage scales with the number of active teammates."
- No worktree isolation: "Two teammates editing the same file leads to overwrites. Break the work so each teammate owns a different set of files." (agents.md: "Agent teams don't isolate teammates in worktrees".)
- Limitations: "One team per session... You can't create additional named teams or share a team across sessions"; "No nested teams"; "Lead is fixed"; "Exiting and resuming leaves in-process teammates stopped"; "Task status can lag"; "No per-teammate permission modes at spawn"; "Split panes require tmux or iTerm2" ("On Windows, run Claude Code and tmux inside WSL").
- Interactive only: "In non-interactive mode with the `-p` flag, including Agent SDK sessions, Claude doesn't spawn teammates".
- Side effect: "while agent teams are enabled, a subagent that Claude names launches as a teammate, so teams can form even when you didn't ask for one."
- Hooks: `TeammateIdle`, `TaskCreated`, `TaskCompleted` (exit code 2 sends feedback / blocks).
- Guidance: "Letting a team run unattended for too long increases the risk of wasted effort."

**Dynamic workflows (Workflow tool)** — [Workflows](https://code.claude.com/docs/en/workflows.md) (raw)
- "A dynamic workflow is a JavaScript script that orchestrates many subagents at once. Claude writes the script for the task you describe, and a runtime executes it in the background while your session stays responsive."
- Availability: "all paid plans, with Anthropic API access, and on Amazon Bedrock, Google Cloud's Agent Platform, and Microsoft Foundry. On Pro, turn them on from the Dynamic workflows row in `/config`." Surfaces: "the CLI, the Desktop app, the IDE extensions, non-interactive mode with `claude -p`, and the Agent SDK."
- Scale row: subagents "A few delegated tasks per turn"; agent teams "A handful of long-running peers"; workflows "Dozens to hundreds of agents per run".
- Opt-in: keyword `ultracode` or "use a workflow"; `/effort ultracode` plans a workflow for every substantive task; bundled `/deep-research`; saved scripts in `.claude/workflows/` or `~/.claude/workflows/` run as `/<name>`; `/workflows` lists runs.
- Hard limits: "Up to 16 concurrent agents by default, fewer when Claude Code has fewer CPUs available... set `CLAUDE_CODE_WORKFLOW_MAX_CONCURRENT_AGENTS` to a value from 1 to 256"; "Up to 4,096 items in a single `parallel()` or `pipeline()` call"; "1,000 `agent()` calls per run"; "No mid-run user input"; no filesystem/shell access from the script itself; no `import()`.
- Advisory size: `workflowSizeGuideline` = `unrestricted` / `small` (<5 agents) / `medium` (<10) / `large` (<50); default `medium`, or `small` on Pro. `Large workflow` warning at "more than 25 agents, or its projected token total passes 1.5 million" (advisory only).
- Resume: paused/stopped/failed runs resume within the same session; "If you background your session or exit Claude Code while a workflow run is in progress, the run doesn't continue on its own."
- Usage-limit pause works only in interactive terminal sessions and local Code-tab sessions, not `-p`, background, Remote Control, or teammate sessions.
- Desktop: "you approve the run from a card that shows the workflow name. The progress view appears in the Background tasks side pane."
- Cost: "A workflow spawns many agents, so a single run can use meaningfully more tokens than working through the same task in conversation."
- Disable: `"disableWorkflows": true` or `CLAUDE_CODE_DISABLE_WORKFLOWS=1`.

**`/goal`** — [Goal](https://code.claude.com/docs/en/goal.md) (raw)
- "The `/goal` command sets a completion condition and Claude keeps working toward it without you prompting each step. After each turn, a model checks whether the condition holds."
- "One goal can be active per session." Condition up to 4,000 characters. Evaluator is the "small fast model"; it "doesn't run commands or read files independently". "Evaluation tokens are billed in addition to main-turn spend."
- "`/goal` works in non-interactive mode, in the desktop app, and through Remote Control."
- "auto mode removes per-tool prompts, and `/goal` removes per-turn prompts."
- Unavailable when `disableAllHooks` is `true` or `allowManagedHooksOnly` is set.

**`/loop` and session cron** — [Run prompts on a schedule](https://code.claude.com/docs/en/scheduled-tasks.md) (raw)
- `/loop 5m <prompt>` fixed interval; `/loop <prompt>` self-paced ("a delay between one minute and one hour"); bare `/loop` runs a built-in maintenance prompt or `.claude/loop.md`.
- Tools `CronCreate`, `CronList`, `CronDelete`; "A session can hold up to 50 scheduled tasks at once." "A recurring task expires 30 days after you create it" (7 days before v2.1.330).
- "Tasks only fire while Claude Code is running and idle." No catch-up for missed fires. Disable with `CLAUDE_CODE_DISABLE_CRON=1`.
- Anthropic's three-way guidance: "Use **cloud tasks** for work that should run reliably without your machine. Use **Desktop tasks** when you need access to local files and tools. Use **`/loop`** for quick polling during a session." Minimum interval: Cloud 1 hour; Desktop "1 minute when Claude sets it, 1 hour in the forms"; `/loop` 1 minute.

**`/schedule` / cloud scheduled tasks (formerly routines)** — [Scheduled tasks](https://code.claude.com/docs/en/routines.md) (raw extracts)
- "A cloud scheduled task, formerly a routine, is a saved Claude Code configuration: a prompt, one or more repositories, and a set of connectors". Research preview. Triggers: schedule, API (`/fire` endpoint, beta header `experimental-cc-routine-2026-04-01`), GitHub event.
- "available on Pro, Max, Ultra, Team, and Enterprise plans"; created at claude.ai/code/routines or with `/schedule` (alias `/routines`).
- "Expressions that run more often than once per hour are rejected." Hourly limits: "Scheduled runs, including one-off runs | 100 per hour | Your account"; "**Run now**, API fires... | 30 per hour | Each scheduled task".
- "Claude creates `claude/`-prefixed branches for its changes." "Scheduled tasks belong to your individual claude.ai account. They are not shared with teammates".
- "In a project, a run can continue a thread rather than start a new session."

**`/ship` and `/steward` (local watch)** — [/ship and /steward](https://code.claude.com/docs/en/ship-command.md) (raw)
- "`/ship` is a Claude Code command that opens a pull request for your change if your branch doesn't have one. Claude reviews your change and works on feedback and failing checks". Steps: Pull request, Review (`/code-review`), Watch, then "**Merge**: once the pull request is ready, merge it yourself". `/steward` skips the review.
- Requirements: v2.1.333+ for GitHub, v2.1.348+ for GitLab/Bitbucket/Azure DevOps; git 2.38+; "On native Windows, a watch needs Git for Windows and Claude Code v2.1.339 or later".
- "No watch starts in plan mode, in `bypassPermissions` mode, or in a background session".
- "Both run in your session, so their work counts toward your plan's usage or API billing."
- During a watch "Claude Code blocks Claude's direct `gh` and `git` commands that merge the pull request, approve it, turn on auto-merge, or force-push." It also refuses `git stash`, `git reset`, `git checkout`, `git add -A`, `git commit -a` from Claude when acting without a user message.
- Watch ends on merge/close, "or seven days pass"; also if "you check out another branch", "The session ends, you start another watch or a `/loop` with a task, you run `/clear`, `/resume`, or `/branch`".
- "While a watch runs, keep the session open, the computer awake, and your pull request's branch checked out." Next change: "work in another folder, such as a second clone of the repository".
- Merge caveat: with auto-merge on, "What Claude does during the watch, such as resolving a thread, can bring that about."
- Repository instructions for watches: `.claude/skills/steward/SKILL.md` (shared with PR Steward).
- Disable: `skillOverrides` `"ship-local": "off"`, `"steward": "off"`, or `CLAUDE_CODE_DISABLE_SHIP=1`.
- Chooser table: "A review alone" → `/code-review`; "Fixes as feedback arrives, from a cloud session" → Auto-fix or `/autofix-pr`; "Agents for whole repositories, billed to an organization" → Claude Ship.

**Claude Ship (Code Review, PR Steward, Claude Approvals)** — [Claude Ship](https://code.claude.com/docs/en/claude-ship.md) (raw)
- "Claude Ship is a set of agents that help get your team's GitHub pull requests ready to merge". "Claude Ship is for organizations on Team and Enterprise plans." "Code Review is generally available. PR Steward and Claude Approvals are in public beta."
- Code Review "posts findings as inline comments on the affected lines, ranked by severity."
- PR Steward "works on failing checks, merge conflicts, and review comments... It pushes commits with its fixes. Steward is designed not to approve or merge pull requests."
- Claude Approvals "is a check that reports who still has to approve"; policy file `.claude/approvals.yml` can set "where Claude can post an approving review". Warning: "If you use GitHub auto-merge or a merge queue with a policy that doesn't require a person's approval, a change can merge without anyone acting."
- Billing: "Each agent is billed on token usage through your organization's usage credits, separately from your plan's included usage." "PR Steward has no spend limit of its own until you set one."
- Not available with Zero Data Retention, HIPAA configuration, or CMEK.

**Headless `claude -p` and Agent SDK**
- Headless page description: "Use the Agent SDK to run Claude Code programmatically from the CLI, Python, or TypeScript." — [docs index](https://code.claude.com/docs/llms.txt)
- Facts from other pages about `-p`/SDK sessions: no teammates are spawned ([Agent teams](https://code.claude.com/docs/en/agent-teams.md)); an inbox socket is bound so a `-p` worker can receive cross-session messages, except in bare mode ([Cross-session messaging](https://code.claude.com/docs/en/cross-session-messaging.md)); workflows run but the Workflow call needs an allow rule (`Workflow` or `Workflow(<name>)`), auto mode, bypass, a hook, or host approval ([Workflows](https://code.claude.com/docs/en/workflows.md)); `/goal` works ([Goal](https://code.claude.com/docs/en/goal.md)); `claude --bg` with `-p` is rejected ([Agent view](https://code.claude.com/docs/en/agent-view.md)); `-p` worktrees are not cleaned up at exit ([Worktrees](https://code.claude.com/docs/en/worktrees.md)).

### Inferences
- None of subagents, teams, or workflows spans sessions: each lives inside one session (teams: "One team per session"; workflows: resumable "in the same session"). Cross-project coordination across 10+ independent worktree sessions is therefore outside what these three are designed for; they are intra-session fan-out tools.
- Agent teams are a poor fit for the reader's setup on native Windows Desktop: experimental, no worktree isolation, split panes need WSL/tmux, and enabling them silently converts named subagents into teammates.
- `/ship`/`/steward` pins one session and one checkout per PR for up to seven days and does not run in background sessions or bypass mode; with one worktree per project that is compatible, but it is a per-session babysitter, not a fleet coordinator.
- For organisation-level PR handling without tying up local sessions, Claude Ship (Team/Enterprise, credit-billed) is the documented route; for individual plans, cloud Auto-fix or `/ship`.

### Gaps
- `headless.md` and the Agent SDK pages were not fetched; concurrency or cost guidance specific to `claude -p` fleets is not confirmed.
- `sub-agents.md` numbers (64/32 concurrent, depth 3, env var names) come from a summarised fetch; verify at https://code.claude.com/docs/en/sub-agents.md#concurrent-subagent-limit.
- PR Steward detail pages (setup, security, spend limits) and Code Review cost page not fetched.
- `costs.md` "agent team token costs" section not fetched (no multiplier figure captured).
- GitHub changelog (github.com/anthropics/claude-code CHANGELOG.md) and support.claude.com articles were not consulted; version numbers above come from the docs pages themselves.

---

## 5. Git worktree support and guidance for parallel sessions

### Takeaway
Worktrees are Anthropic's stated mechanism for file isolation between parallel local sessions ("Use them for sessions you run yourself"); Claude Code creates them under `.claude/worktrees/` via `--worktree`, `EnterWorktree`, Desktop's **Worktree** toggle, background sessions, subagent `isolation: worktree`, and Remote Control `--spawn worktree`, and it enforces isolation by blocking edits and git redirects into the main checkout.

### Cited Findings
(All from [Worktrees](https://code.claude.com/docs/en/worktrees.md), raw, unless noted.)
- "Pass `--worktree` or `-w` with a name to create a worktree and start Claude in it. By default, the worktree is created under `.claude/worktrees/<name>/` at your repository root, on a new branch named `worktree-<name>`".
- "Worktrees are one of several ways to run Claude in parallel. They isolate file edits. Subagents split work up inside one session, and cross-session messaging lets Claude pass findings between the sessions in your worktrees."
- `EnterWorktree` / `ExitWorktree` tools; entering a path outside `.claude/worktrees/` always prompts ("only `bypassPermissions` mode skips it"). Both tools are removed when `permissions.blockWritesOutsideWorkingDirectories` is on.
- Base branch: `worktree.baseRef` = `"fresh"` (default; "branch from the repository's default branch on the remote") or `"head"`. "You can't set `worktree.baseRef` to a branch name."
- PR worktrees: `claude --worktree "#1234"` creates `.claude/worktrees/pr-<number>`.
- `.worktreeinclude` (gitignore syntax) copies gitignored files into every worktree Claude Code creates, including "parallel sessions in the desktop app".
- Enforcement while isolated: blocks `Edit`/`Write`/`NotebookEdit` targeting the main checkout; blocks commands whose working directory resolves to the main checkout; blocks detectable git redirects (`git -C`, `--git-dir`, `GIT_DIR`, `GIT_WORK_TREE`). "For PowerShell commands, Claude Code applies only the working-directory check." Non-git writes (`cp`, redirects) and scripted git can still reach the main checkout.
- Shared with the main checkout: the `.git` directory; project-scope plugins; "Permission approvals: choosing 'Yes, and don't ask again'... saves the rule to the main checkout's `.claude/settings.local.json`. The rule applies in the main checkout and in every other worktree" — but "On Windows... the rule stays with that worktree."
- Cleanup: interactive exit prompts keep/remove if there is work; clean unnamed sessions auto-remove. "Non-interactive runs with `-p` have no exit prompt, so Claude doesn't clean up their worktrees". Subagent and background-session worktrees are swept after `cleanupPeriodDays` unless they hold work. Claude Code takes a `git worktree lock` on agent/background worktrees.
- Windows: "On Windows, removing a worktree doesn't delete files outside it. If a folder inside the worktree is a link to somewhere else, such as an NTFS junction or a directory symlink, Claude Code deletes only the link."
- Symlink refusal: "Claude Code refuses to create a worktree when `.claude`, `.claude/worktrees`, or the worktree directory itself is a symlink".
- Name reuse warning: after `git worktree remove`, reusing the name "overwrites the `worktree-<name>` branch without checking for unmerged commits."
- Manual worktrees (`git worktree add ../project-feature-a -b feature-a`, then `cd` and `claude`) are documented for "a specific existing branch or place the worktree outside the repository"; the periodic sweep leaves these alone.
- Hooks: `WorktreeCreate` / `WorktreeRemove` replace git logic (and placement); `${CLAUDE_PROJECT_DIR}` does not follow `EnterWorktree`, `cwd` does.
- Large-repo guide exists: "sparse worktrees" are mentioned in the description of [Set up Claude Code in a monorepo or large codebase](https://code.claude.com/docs/en/large-codebases.md) — [docs index](https://code.claude.com/docs/llms.txt).
- Agent-team guidance pointing back to worktrees: "Manual parallel sessions: Git worktrees let you run multiple Claude Code sessions yourself without automated team coordination". — [Agent teams](https://code.claude.com/docs/en/agent-teams.md)

### Inferences
- Sibling-directory worktrees created with `git worktree add` (outside `.claude/worktrees/`) are a supported, documented pattern, but they sit outside Claude Code's automatic cleanup and its `--worktree <name> --resume` conventions.
- On Windows, "don't ask again" approvals are per-worktree rather than shared, so permission allowlists must be in committed/user settings to apply across a fleet.
- Isolation enforcement is weaker for PowerShell than Bash (working-directory check only).

### Gaps
- `large-codebases.md` not fetched: sparse-worktree settings (e.g. a `worktree.sparsePaths`-style key) and monorepo guidance on parallel sessions are unconfirmed.
- `worktree.symlinkDirectories` or similar keys: not found in the pages read.

---

## 6. Official statements on how many parallel sessions are practical, and what coordinates them

### Takeaway
Anthropic publishes no single recommended number of parallel sessions. The documented numbers are per-mechanism caps and rules of thumb, and the recurring constraint is usage: parallel sessions consume quota roughly linearly. On "what coordinates them", the docs assign coordination to the user (worktrees, agent view, Desktop), to a lead Claude within one session (teams), to a script (workflows), or to the Project coordinator (projects); cross-session messaging is described as a support tool, not a coordinator.

### Cited Findings
- "running ten agents in parallel uses quota roughly ten times as fast as running one." — [Agent view](https://code.claude.com/docs/en/agent-view.md)
- "Running several sessions or subagents at once multiplies token usage." — [Run agents in parallel](https://code.claude.com/docs/en/agents.md)
- "Running multiple tasks in parallel consumes more rate limits proportionately." — [Claude Code in the cloud](https://code.claude.com/docs/en/claude-code-on-the-web.md)
- "You reach your usage limits sooner with a project than with a single session, especially on a Pro plan." — [Projects](https://code.claude.com/docs/en/claude-projects.md)
- Agent teams: "Start with 3-5 teammates for most workflows"; "There's no hard limit on the number of teammates". — [Agent teams](https://code.claude.com/docs/en/agent-teams.md)
- Workflows: 16 concurrent agents by default (configurable 1–256), 1,000 `agent()` calls per run. — [Workflows](https://code.claude.com/docs/en/workflows.md)
- Subagents: concurrency cap 64 (>4 GB memory) or 32; depth 3. — [Subagents](https://code.claude.com/docs/en/sub-agents.md) [summarised fetch]
- `/batch`: "5 to 30 worktree-isolated subagents". — [Run agents in parallel](https://code.claude.com/docs/en/agents.md)
- Remote Control server: "`--capacity <N>` Maximum number of concurrent sessions. Default is 32." — [Remote Control](https://code.claude.com/docs/en/remote-control.md)
- Cloud scheduled runs: 100 per hour per account. — [Scheduled tasks](https://code.claude.com/docs/en/routines.md)
- Desktop: Claude "sees the 20 most recently active sessions" by default (listing default, not a cap). — [Desktop](https://code.claude.com/docs/en/desktop.md) [summarised fetch]
- Supporting-tool framing: "Three more tools support this work without being a way to run agents themselves: Worktrees... Cross-session messaging... `/batch`". Cross-session messaging lets "sessions you run yourself... pass findings and status between themselves." — [Run agents in parallel](https://code.claude.com/docs/en/agents.md)
- Coordinator framing: "In a project, Claude starts and tracks the sessions instead of you". Agent view: "you still start each one and give it its task yourself." — [Projects](https://code.claude.com/docs/en/claude-projects.md)

### Inferences
- For 10+ simultaneous local worktree sessions in the Desktop app, the documented coordinator is the user, assisted by cross-session messaging, Desktop's session start/list/message abilities, PR monitoring per session, and scheduled tasks. The only documented Claude-as-coordinator across whole sessions is Projects, whose local-thread mode (Remote Control + per-thread worktree) is the closest official match — at the cost of threads being coordinator-started, and local threads not loading project memory.
- A hybrid is consistent with the docs: Projects (local threads via `claude remote-control --spawn worktree` or Desktop **Folders**) for dispatch and tracking; repository hooks/permissions still apply because local threads use the machine's settings; cross-session messaging for peer "what landed" notices; `/ship` or cloud Auto-fix per PR.
- Machine resource limits for many local sessions are not quantified in docs; the only resource-related statements are CPU-scaled workflow concurrency and memory-scaled subagent concurrency.

### Gaps
- No official statement of a recommended maximum number of concurrent local sessions per machine or per plan: not found in official docs.
- No official guidance specific to "one monorepo, 10+ worktrees, Windows Desktop": not found in official docs.
- No Anthropic engineering blog post on multi-session orchestration was retrieved in this pass; only the Projects launch post was read.
