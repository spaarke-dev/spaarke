# Spaarke Legal AI Accelerator: setup and user guide (individual edition) — DRAFT for owner review

> Draft 2026-11-26, from the tests to date (`notes/poc-e2e/results.md`, through Word desktop round 2). **Checked
> 2026-12-10** against the RC1 package (`Spaarke Legal Accelerator - Individual base v1.0.0-rc.1.zip`, built
> 2026-12-09 from master 9e02a350, 81 entries) and the RC1 skills; the changes are listed under the accuracy checks at
> the end. The package's *Read me first* (`src/accelerators/build/package_docs.py`) carries the same install, Word
> and Cowork steps in short form from PR #4068; this guide is the long form and the source for the one-page quick
> cards. Items marked **[TO CONFIRM]** need an answer from the owner or one more test. The RC1 proof pass (P1–P9)
> has not run yet, so the steps are as tested on earlier builds.

---

## 1. What the accelerator is

The Spaarke Legal AI Accelerator is **a set of files you put in your OneDrive**. It gives Microsoft 365 Copilot two
things it doesn't have by itself:

- **Playbooks**: your positions on each document type (for example a mutual NDA, or a legal hold notice for
  employees), topic by topic, with what is acceptable, what is a fallback and what must be escalated.
- **Review procedures**: step-by-step instructions that make Copilot review a document against a playbook the same
  way every time, rate each topic, and prepare tracked changes.

There is no software to install and nothing for IT to do, as long as your Copilot licence, Microsoft's Legal plugin
and Cowork are turned on. You use it in two places:

| Where | What it is | What you use it for |
|---|---|---|
| **Word** (the desktop app for Windows) | The Copilot pane inside Word | Review the contract you have open and apply the changes as tracked changes with comments. Draft from a template or precedent |
| **Cowork** (in the Microsoft 365 Copilot app) | Copilot's workspace for longer tasks | Build a full review package (redline, clean copy, summary page) without opening Word. Review a folder of NDAs at once |

## 2. Three words to keep apart

People get confused because "playbook" and "skill" each mean more than one thing in Copilot.

| Word | What it is | Where it lives |
|---|---|---|
| **Playbook file** | Our file for one document type, for example `Spaarke NDA – Mutual v1.3.docx`. This is the master you keep up to date | `Documents/Cowork/Playbooks/<document type>/` in your OneDrive |
| **Saved playbook** | A copy Word keeps after you choose *Save playbook*. It is **not a file**: you won't find it in OneDrive. It **does not change** when the file changes | Inside Copilot. You see the list when you choose *Review contract with a playbook* |
| **Skill** | A procedure Copilot follows. **Microsoft's** skills come with the Legal plugin (in Word: *Review contract*, *Draft new contract from a precedent*, *Create playbook*). **Ours** run in Cowork (`/spaarke-nda-review`, `/spaarke-legal-hold-review`, `/spaarke-nda-library-review`, `/spaarke-accelerator-setup`) | Microsoft's: built into Copilot. Ours: `Documents/Cowork/Skills/` |

Other Word files with "playbook" in their name (for example `mutual-nda-review-playbook.docx`) are drafts that
Word's *Create playbook* made, or old test copies. They are not your playbooks. Don't use them.

## 3. Which tool for which job

| I want to… | Use | Start with |
|---|---|---|
| Review a contract and get tracked changes in the document I have open | Word | `/` → **Review contract with a playbook** → pick the saved playbook |
| Review a legal hold notice (or another document that is not a contract) | Word | Agent mode, *Chat only*, attach the playbook file |
| Get a redlined copy, a clean copy and a one-page summary without opening Word | Cowork | `/spaarke-nda-review` or `/spaarke-legal-hold-review` |
| Review a whole folder of NDAs | Cowork | `/spaarke-nda-library-review` |
| Draft a contract from our approved form | Word | `/` → **Draft new contract from a precedent** |
| Draft a notice from a template and the matter's facts | Word | Agent mode, *Allow editing*, attach the template and the facts |
| Check who must approve and sign | Word or Copilot chat | Attach the approval policy and ask |

## 4. What's in the package and where each file goes

You get one zip file. Extracting it into your OneDrive **Documents** folder puts every file in the right place:

```
Documents/
└─ Cowork/                         ← Cowork's own folder (Microsoft made it)
   ├─ Skills/                      ← OURS. Cowork loads these by itself. Don't open or change them
   │  ├─ spaarke-nda-review/
   │  ├─ spaarke-legal-hold-review/
   │  ├─ spaarke-nda-library-review/
   │  └─ spaarke-accelerator-setup/
   ├─ Playbooks/                   ← OURS. Your playbook files
   │  ├─ Start here/               ← Read me first, the custom instruction text, two agent recipes
   │  ├─ NDA/
   │  │  ├─ Spaarke NDA – Mutual v1.3.docx                  ← for Word (attach it, or save it as a saved playbook)
   │  │  ├─ Spaarke NDA – Mutual v1.3 (agent knowledge).docx ← for the optional agents only
   │  │  ├─ Spaarke NDA – Receiving v1.0 …, Disclosing v1.0 … ← the same two files for one-way NDAs, one per side
   │  │  └─ Playbook master/                                 ← for Cowork (our skills read these): the three .md masters
   │  ├─ Legal Hold Notice/        ← the same three files for the legal hold notice playbook
   │  └─ Review method/
   │     └─ Spaarke Review Method.docx  ← for the rated chart in Word (optional)
   ├─ Profile/                     ← OURS. Your name and defaults, written by /spaarke-accelerator-setup
   └─ Projects/, Tasks/, AGENTS.md ← COWORK'S. Leave them alone
```

Two other folders you may notice, both **Copilot's own**. Put nothing of yours in them:

- `Documents/Copilot/Created/`: files Copilot makes, including drafts from Word's *Create playbook*.
- `Microsoft Copilot Chat Files/`: copies of files you upload into a chat **from your PC** **[TO CONFIRM folder]**.
  This is why you should attach from OneDrive rather than from your PC: each upload makes another copy that search
  later finds.

## 5. Set up (once, about 20 minutes)

1. **Check the prerequisites** (ask IT if unsure): a Microsoft 365 Copilot licence, Microsoft's **Legal** plugin
   turned on, and **Cowork** turned on with credits. Word reviews need **Word for Windows**; Word in the browser
   has no Legal plugin.
2. **Put the package in your OneDrive `Documents` folder.** The zip holds one folder, `Cowork`, which must end up
   as `Documents/Cowork` (in OneDrive on the web: **My files › Documents › Cowork**). Keep the folder and file
   names as they are. Two ways:
   - **With OneDrive on your PC** (the usual way): in File Explorer, right-click the zip › **Extract All…**, and
     choose your OneDrive's `Documents` folder (for example `OneDrive - <your firm>\Documents`) as the
     destination. If Windows asks, choose *Replace the files in the destination*.
   - **Without OneDrive on your PC:** extract the zip anywhere on your PC, then in OneDrive on the web open
     **My files › Documents** and drag the extracted `Cowork` folder in (or **Upload › Folder**). OneDrive on the web
     cannot open a zip by itself.

   If you have never used Cowork, `Documents/Cowork` won't exist yet; extracting creates it, and Cowork adds its own
   folders next to ours the first time you use it.
3. **Wait about 15 minutes** so Copilot's search can find the new files. Then open Cowork, type `/` and check that
   `spaarke-nda-review`, `spaarke-nda-library-review`, `spaarke-legal-hold-review` and `spaarke-accelerator-setup` are listed (they also show under
   **Plugins › Cowork › Added**). If they are not, check that the skills are in `Documents/Cowork/Skills/`, not in a
   second `Cowork` or `Documents` folder inside it.
4. **Save each contract playbook in Word** (once per playbook version):
   1. Open Word for Windows and any NDA.
   2. In the Copilot pane, type `/` and choose **Review contract with a playbook** → **New playbook**.
   3. Attach `Documents/Cowork/Playbooks/NDA/Spaarke NDA – Mutual v1.3.docx` **from OneDrive** (**+** › attach a
      cloud file), not from your PC. If you review one-way NDAs, repeat steps 2–4 for the Receiving and Disclosing
      files.
   4. When Copilot shows the playbook card, choose **Save playbook**. (If it asks what to do with the file, choose
      **Extract playbook only**.)
   5. If an older saved playbook for the same document type is in the list, delete it: **[TO CONFIRM: the owner's
      route]**.
5. **Run setup in Cowork** (optional, recommended): open the Microsoft 365 Copilot app, switch to **Cowork**, and
   type `/spaarke-accelerator-setup`. It checks your setup and saves your name and defaults in `Cowork/Profile/`. Run it
   **after** extracting the package, and again after you add or update a playbook: the profile records which
   playbook you use, and a stale profile makes the review skills stop and ask which one to use (for example "your
   profile still says Spaarke baseline").
6. **Custom instruction** (optional): open `Start here/Spaarke – Custom instruction.txt`, copy all of it, and paste
   it in Copilot › Settings › Personalization › Custom instructions, below anything you already have. Save. It only
   affects **Copilot chat and agents**: Word and Cowork don't read it.
7. **Agents** (advanced edition only, optional): build them from the two recipes in `Start here/`.

## 6. Using it in Word

**The one rule: start with `/`.** Copilot in Word uses your playbook only when you pick the skill and the playbook.
If you just type *review this NDA*, you get a general review that ignores your playbook.

Before you start, save a copy of the document under a new name (File › Save a copy) and work on the copy.

### Review a contract

1. Open the contract in Word for Windows. (In the browser: **Editing › Open in Desktop App**.)
2. In the Copilot pane, type `/` and choose **Review contract with a playbook** (or click that suggested prompt).
3. Pick the saved playbook **with the newest version in its name** (for example *Spaarke NDA – Mutual v1.3*; for a one-way NDA, Receiving or Disclosing, for the side you represent).
   No saved playbook yet? Choose **New playbook** and attach the file from `Cowork/Playbooks/<type>/`.
4. Wait. A review takes about 3 to 5 minutes. Copilot lists each topic as acceptable, needs review or not
   acceptable, with a suggested edit.
5. To put the changes in the document: **Apply all › Apply edits with comments**. They appear as tracked changes
   with a comment on each, in your name.
6. Optional rated chart: in the same chat, attach `Cowork/Playbooks/Review method/Spaarke Review Method.docx` and
   type *Follow the attached review method to produce the topic-by-topic chart for the review you just ran.*

Good to know:
- A contract review takes **one** playbook and nothing else. Attaching a second file gives *"I can only use one
  attached file as a playbook"*.
- Don't add other plugins or connectors to the chat; they can take the request over and give a general answer.
- To see deletions struck through in the text rather than in balloons: Review › Show Markup › Balloons › Show All
  Revisions Inline.

### Review a document that is not a contract (for example a legal hold notice)

1. Open the notice. Switch the Copilot pane to agent mode and **Chat only**.
2. Attach `Cowork/Playbooks/Legal Hold Notice/Spaarke Legal Hold Notice – Employee Custodians v1.0.docx` and type
   *Review this notice against the attached playbook.* The review method is inside that file, so you get the rated
   table with 🟢🟡🔴.
3. You can attach more than one file here, such as a policy or the matter's facts.
4. To apply the changes: in the same chat, switch to **Allow editing** and ask for them as tracked changes with a
   comment on each.

### Draft a contract from an approved form

1. Open a blank document. Type `/` and choose **Draft new contract from a precedent**.
2. Attach your approved form (keep one per agreement type in `Cowork/Playbooks/<type>/Templates/`) and say who the
   other party is. Copilot drafts in the document.

### Draft a notice from a template

Open a blank document, agent mode, **Allow editing**. Attach the approved template **and** the matter's facts (for
example the demand letter) and ask Copilot to draft from the template using those facts. Use a template rather than
an old notice from another matter: names and dates from the old matter can carry over. Then review the draft as
above.

### Ask about a policy

Attach the policy (for example `Acme NDA Approval and Signature Authority Policy v1.0.docx`) and ask, for example,
*who must approve and sign this NDA?* Copilot answers from the policy and cites it.

## 7. Using it in Cowork

1. Open the Microsoft 365 Copilot app and switch to **Cowork**.
2. Type `/spaarke-nda-review` (or `/spaarke-legal-hold-review`) and attach or name the document. Unlike Word, Cowork finds the
   playbook in `Cowork/Playbooks/` by itself.
3. The first card asks only what your profile doesn't already say, including **Review first, then redline** or
   **Straight to the redline**. Pick an option, then click **Submit** (picking alone does nothing).
4. Cowork shows the review in the chat: the topics that need attention (🔴 must change, 🟡 acceptable fallback or
   small difference) and the list of changes. With *Review first*, one card asks you to approve the changes; with
   *Straight to the redline*, it builds at once. If a card offers email, choose **No email**.
5. The legal hold review saves one redline next to the original, with a colour-coded Review summary on page 1.
   The NDA review builds five files: an internal redline with a summary page and a comment on each change, an external redline
   without comments, a clean copy, a review dashboard and an Excel audit pack. They're saved in this task's Cowork
   output folder, and the reply ends with a card for each one; they're also listed under **Output** on the right.
   - **Click the redline card** to open it in Word on the right, with the tracked changes and comments. **Open in
     Word** takes it to Word for Windows, where you can keep working with the Legal plugin.
   - **Click the dashboard card** to see the colored dashboard on the right.
   - To have the files beside your original as well, say so in the request. Cowork asks you to approve that save.

### Review a set of NDAs at once (library review)

1. In Cowork, type `/spaarke-nda-library-review` (or ask for "a grid of these NDAs by playbook topic") and name the
   OneDrive or SharePoint folder, or attach the files. Up to 20 `.docx` or `.pdf` NDAs per run.
2. Cowork shows the plan (documents, playbook, outputs) on one card: **Start**, then **Submit**.
3. It reviews the NDAs one at a time and builds `NDA Library Review.xlsx` (the grid: one row per NDA, one column per
   playbook topic, each cell 🟢/🟡/🔴 with the clause, plus a sheet with each quote), `NDA Library Review -
   Dashboard.html` (heatmap and the top issues) and a `NDA Library Review - data` folder (kept so the run can be
   checked). Quotes from `.docx` files are checked word for word by script; quotes from PDFs are marked unchecked.
   The chat shows the grid in color (one row per NDA, a column for each topic that isn't green everywhere), and the
   reply ends with file cards: **click the dashboard card** to see the heatmap on the right.
4. It then offers to redline the NDAs with red cells with `/spaarke-nda-review`, one at a time.

`/spaarke-accelerator-setup` checks your setup.

## 8. Keeping playbooks current

- **The playbook file is the master.** When you receive a new version, extract the new package into `Documents`
  (replace the files). Cowork uses the new file straight away; agents within about 15 minutes.
- **Extracting deletes nothing.** After an update, delete each older playbook version from `Cowork/Playbooks/`
  (for example Mutual v1.2 once you have v1.3): the Word file, the *(agent knowledge)* copy and the `.md` in
  *Playbook master*. Then run `/spaarke-accelerator-setup` again.
- **Word does not.** A saved playbook is a copy taken when you saved it. For each new version: save the new file as
  a saved playbook (section 5, step 4) and **delete the old one**.
- The version is in every name (*v1.3*). If the saved playbook's version doesn't match the file in
  `Cowork/Playbooks/`, it is out of date.
- Keep only the current file. Copilot's search finds old copies anywhere in your OneDrive, so don't keep copies or
  old versions next to them, and don't rename the files.

## 9. Where things end up

| What | Where |
|---|---|
| Word review edits | Tracked changes and comments in the document you have open |
| Saved playbooks | Inside Copilot, not a file. List: `/` → Review contract with a playbook (and **View all**) |
| Word's *Create playbook* drafts | `Documents/Copilot/Created/` |
| Files you upload into a chat from your PC | A new copy in OneDrive **[TO CONFIRM folder]** |
| Cowork redlines, clean copy, dashboard, audit pack | This task's Cowork output folder (`Documents/Cowork/Tasks/<task>/output`): cards in the reply and **Output** on the right. Also beside the original if you ask |
| Library review grid, dashboard and data folder | The same: the task's Cowork output folder, plus any folder you name |
| Your profile | `Documents/Cowork/Profile/legal-profile.md` |

## 10. When something looks wrong

| You see | Why | Do this |
|---|---|---|
| A general review with no topics from your playbook | You didn't pick the skill and playbook | Start again with `/` → Review contract with a playbook |
| An old position (for example 3 years where the playbook says 2) | You picked an out-of-date saved playbook | Delete it and save the current file |
| No *Review contract* in Word | You're in Word in the browser | Editing › Open in Desktop App |
| *"I can only use one attached file as a playbook"* | Contract reviews take one file | Attach only the playbook |
| Copilot offers another plugin or connector | It matched a word in your prompt | Decline, and start again with `/` |
| Your custom instruction seems ignored in Word or Cowork | It applies only to Copilot chat and agents | Nothing to fix; the playbooks and skills carry the method |
| Cowork's card says "changes listed above" with nothing above | An old version of our skill | Extract the current package (fixed 2026-11-25) |
| Cowork asks whether to use the playbook or "Spaarke baseline" | Your profile names a different playbook from the one in `Cowork/Playbooks/` | Choose the playbook, then run `/spaarke-accelerator-setup` again |
| The reply lists file names but there are no cards, and nothing under **Output** | The files were saved only to another folder | Ask Cowork to save a copy in its output folder, or open them from that folder in OneDrive |
| You chose an option on a Cowork card and nothing happens | The card needs **Submit** as well | Click Submit |
| The skills are not listed after `/` in Cowork | The `Cowork` folder landed in the wrong place (for example `Documents/Documents/Cowork` or `Documents/Cowork/Cowork`) | Move it so the skills are in `Documents/Cowork/Skills/` |

---

## Open items for the owner (not part of the guide)

1. **Deleting a saved playbook:** what is the route you found (View all › …)? The guide needs the clicks.
2. **"There were 24"** after Apply edits with comments: 24 topics or 24 comments?
3. **Custom skills in Word** (new panel, "your Skills folder"): when convenient, click *Skills folder* and note the
   path. If it is `Documents/Cowork/Skills/`, our skills may run in Word too, and section 6 changes.
4. **Script probe in Word desktop (WP-1)**: did you run *run the script probe*, and what did it answer?
5. **Where an upload from the PC lands**: the guide says `Microsoft Copilot Chat Files/`; I can check that in
   OneDrive if you want.
6. **Format**: keep this as the *Read me first* (Word file in `Start here/`), plus one-page quick cards per task?
7. **Agents in the base package (new 2026-12-02).** The base zip ships both agent recipes and both
   `(agent knowledge)` files, and its *Read me first* says "Agents are optional". This guide (and the standing rule
   that agents belong to the advanced tiers only) says the base is files only. One of them has to change: drop the
   recipes and agent-knowledge files from the base build, or say in this guide that the base includes them.
8. **Read me first:** brought in line with this guide by PR #4068 (2026-12-10). The RC1 zips built on 2026-12-09
   still carry the old text until they are rebuilt after that PR merges.

## Giving the accelerator to a new user (owner note, not part of the guide)

1. Check their prerequisites (§5 step 1). Nothing to install and no tenant upload: the base edition is files only.
2. Send the install zip, `Spaarke Legal Accelerator - Individual base v<version>.zip`, and point them to *Start
   here/Spaarke – Read me first.docx* inside it (or this guide once approved). For a trial, also send
   `Spaarke test documents v<version>.zip`, extracted into `Documents/`. Never send `answer-key/`.
3. They follow §5: extract, wait and check the four skills, run `/spaarke-accelerator-setup`, save the contract
   playbooks in Word.
4. A first run to check it works: `/spaarke-nda-review` in Cowork on `Brightwater Mutual NDA.docx` from the test
   documents, and the same NDA in Word with the saved playbook.

## Accuracy check 2026-12-02 (what changed in this draft)

Checked against the built zip (entries listed from the file) and the tests through C-2 and L-1.

| Section | Was | Now | Evidence |
|---|---|---|---|
| §5 step 2 | "Extract the zip into your OneDrive `Documents` folder" | How: Extract All into the synced `Documents` folder, or extract on the PC and drag `Cowork` into My files › Documents on the web. The zip's root is `Cowork/`; OneDrive on the web can't open a zip | zip listing; OneDrive paths show the folder as `Documents/Documents/Cowork` from the drive root |
| §5 step 3 | Wait 15 minutes | Then check the four skills are listed after `/` in Cowork | C-1 |
| §5 step 5 | Run setup | Run it after extracting and after each playbook change | L-1: stale profile → plan card asks "Use Spaarke baseline?" |
| §7 | Card, then files "next to the original or in the task folder" | Option + **Submit**; five files named; saved next to the original after an *Upload file content* card | C-2, Act 6 |
| §7 | One line on the library review | Its own steps: plan card, outputs, quote checks, offer to redline | L-1 |
| §9, §10 | — | Output places updated; three new troubleshooting rows | C-2, L-1 |
| §7, §9, §10 (later 2026-12-02) | Saved next to the original | Cowork output folder; file cards; one-click preview on the right; color tables; *Straight to the redline*. **Depends on PR #3547 merging and a fresh re-test** | D-1 |
| Unchanged and still right | §2–§4 (names, folders, the four skills, playbook files v1.2 and Legal Hold v1.0, Start here contents), §6 Word steps, §8 | | zip listing; Word rounds 1–2 |

## Accuracy check 2026-12-10 (RC1)

Checked against the RC1 install zip (entries listed from the file) and the RC1 skills' SKILL.md.

| Section | Was | Now | Evidence |
|---|---|---|---|
| Header | Read me first still the old text | Read me first carries the same steps (PR #4068) | #4068 |
| §1 | "a draft for attorney review, not legal advice" | Removed | Owner 2026-12-04: no disclaimers |
| §2, §4, §5, §6, §8 | NDA Mutual v1.2 only | Mutual v1.3, plus Receiving v1.0 and Disclosing v1.0 for one-way NDAs | zip listing; #3855, #3974 |
| §8 | Replace files on update | Extracting deletes nothing: delete older playbook versions, then run setup again | v1.2 deleted in #3974 |
| §7 | Depends on #3547 and a re-test | #3547 merged; five files in the task output folder and cards match the RC1 skill. Legal Hold still saves next to the original. Re-test is P3/P6 | SKILL.md §Deliver |
| Owner note | — | Giving the accelerator to a new user | — |
