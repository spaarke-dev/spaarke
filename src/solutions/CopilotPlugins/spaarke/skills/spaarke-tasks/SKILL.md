---
name: spaarke-tasks
description: "List, open, create and complete the signed-in person's tasks, to-dos, reminders and deadlines in Spaarke, where their legal work is kept and each task is filed under a matter or project. Use whenever the person asks what tasks or to-dos they have, what is due today or this week, what is overdue, which filing deadlines or follow-ups are coming up, or which tasks are on a matter, and whenever they ask to add a task, to-do or reminder or to mark one done. For example 'what tasks do I have due this week?', 'which of my filing deadlines are overdue?', 'create a task on matter MAT-000113 due Friday' or 'remind me to call the client by Monday'. Use this instead of Microsoft To Do, Planner, flagged mail or action items drawn from email, unless the person names one of those. Not for calendar meetings or Outlook events, the decisions waiting in the Decide lane, or a full daily briefing (the spaarke-briefing skill does that)."
---

# Spaarke tasks

Use this skill for the person's tasks, to-dos, reminders and deadlines. In Spaarke these are kept as task events, each filed under a matter or project. They are not Microsoft To Do or Planner tasks, and not action items from email.

The tools come from the connector "Spaarke MCP". They run as the signed-in person, so they see only the tasks and matters that person's Spaarke account may see.

## Use Spaarke, not To Do, Planner or mail

When the person asks about their tasks, to-dos, reminders or deadlines, use the steps below, even if they do not say "Spaarke". Do not answer from Microsoft To Do, Planner, flagged mail or action items found in email, and do not create the task there. Use those only when the person names one of them.

## List tasks

Call `spaarke_list_tasks`. All its arguments are optional:

- `status`: `open` for outstanding tasks (use it for "what do I have", "what's due", "what's overdue"), `completed` or `cancelled`. Leave it out only when the person asks for every task.
- `dueDateFrom` and `dueDateTo`: a due-date range, as yyyy-MM-dd. For "overdue", send `status` `open` and `dueDateTo` as yesterday. For "this week", send the week's first and last day.
- `priority`: `low`, `normal`, `high` or `urgent`, only when the person names one.
- For the tasks on one matter: first call `spaarke_find_records` with the matter number or name, then send `regardingRecordType` `matter` and `regardingRecordId` the matter's id. Use `project` for a project.
- `pageNumber` and `pageSize` (up to 100) when the person wants more than the first page.

Show each task's subject, due date, status, priority and matter. Say how many there are. If the list is empty, say so plainly.

## Open one task

Call `spaarke_get_task` with `taskId`, the id from the list. Use it when the person asks about one task ("open the second one", "tell me more about it").

## Create a task

1. If the person named a matter or project, call `spaarke_find_records` to get its id. If more than one matches, ask which one. Do not guess.
2. Call `spaarke_create_task` with `subject`, and, when given: `description`, `dueDate` (yyyy-MM-dd; work out "Friday" or "next week" from today), `priority`, and `regardingRecordType` with `regardingRecordId`. Send an `idempotencyKey` you make up once for this task, and send the same key again on a retry.
3. Copilot asks the person to allow the tool. Wait for them.
4. Tell them the task was created, with its subject, due date and matter, and give the link.

## Complete a task

Call `spaarke_complete_task` with `taskId` and an `idempotencyKey` you make up once. If you do not have the task's id, list the tasks first and ask which one. Completing a task that is already completed changes nothing.

## What not to do

- Do not create, complete or change a task the person did not ask for. There is no tool to reopen, cancel or delete a task: say so and point them to Spaarke.
- Do not invent a matter, a task or a due date. Ask when one is missing or unclear.
- If a tool is not available, tell the person the "Spaarke MCP" connector is not connected for them and that they need to connect it or ask their administrator. Do not fall back to To Do or Planner without saying that the task will not be in Spaarke.
- If a tool returns an error, tell the person in one sentence what it says. Do not guess a cause and do not retry in a loop.
