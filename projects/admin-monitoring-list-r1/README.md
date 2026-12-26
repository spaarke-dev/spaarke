# One monitoring list for administrators (admin-monitoring-list-r1)

> **Status**: Design agreed by the owner and [spec](spec.md) written (2026-12-25). No tasks or code, and nothing changed on any environment.

## In plain language

Today Spaarke tells you about its own problems in many places: Azure e-mails, bell messages, log files and technical routes. There is no single place to look.

**The proposal:** a list called "System alerts" in the ADMIN area of the model-driven app.

- **One line per problem.** If a job fails 200 times, you see one line that says "200 times".
- **It says what to do**, with a link where there is something to open.
- **You can take a problem** ("Acknowledged"), so others see that someone is on it. The line closes by itself when the system can see that the cause is gone. A few kinds, such as a failed rules run, are closed by a person.
- **You get a bell message** when a new problem opens, not each time it repeats.
- **No client names** in the list.

The first version covers all scheduled jobs. After that come messages that failed for good, held inbound e-mails (today's bell for those stays until then), the rules engine (failed daily checks, rights without a paralegal, failed runs) and Azure alerts.

If the whole system is down, this list cannot tell you. The Azure e-mail stays for that.

**Not part of this:** deadline reminders to lawyers and paralegals (#4477). Those are messages about someone's own work.

**Decided:** the owner agreed to all six recommendations on 2026-12-25; see [design.md, section 10](design.md#10-owner-decisions). Each change on an environment still needs a separate yes.

## Next steps

1. The owner reviews `spec.md`, above all its assumptions.
2. `/project-pipeline`, which also registers the project on the portfolio board.
