# Deferrals and issues: admin-monitoring-list-r1

### ISSUE-001 — Schema-script membership guard skips scripts that create through EbillingSchema.psm1

- **Found**: 2026-12-26, task 001
- **Status**: Open
- **GitHub**: [#4735](https://github.com/spaarke-dev/spaarke/issues/4735)
- **Summary**: the guard looks for the solution header in the script's own text; seven scripts are skipped. All seven do the check today.
