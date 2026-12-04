#!/usr/bin/env python
"""PreToolUse hook: a session asks the human before it opens a Microsoft tenant admin portal in a browser.

Owner rule R6 (Copilot registration rules, approved 2026-11-30; .claude/constraints/copilot-tenant.md): every
admin-center, Entra, Azure portal, Copilot Studio, Power Platform admin and Teams Developer Portal action is made
by the owner. Sessions write the steps and ask for screenshots; they never click admin actions there (root
CLAUDE.md section 9). This hook turns a browser navigation to one of those portals into a permission prompt, so the
human sees it and decides. It never denies: reading a page with the owner watching is sometimes what they want.

Applies to the browser navigation tools (`mcp__*navigate`, `mcp__*preview_start`): Claude's built-in browser and
Claude in Chrome, local or remote. It checks `tool_input.url` only; "back" and "forward" pass.

Fails open: unreadable input, an unknown tool, a URL it cannot parse or any internal error lets the call through.
Enforced by: this hook; controls in scripts/quality/tests/test_guard_tenant_admin_browse.py.
"""
import json
import re
import sys
from urllib.parse import urlsplit

ADMIN_HOSTS = (
    "admin.microsoft.com",
    "admin.cloud.microsoft",
    "portal.azure.com",
    "entra.microsoft.com",
    "copilotstudio.microsoft.com",
    "copilotstudio.preview.microsoft.com",
    "admin.powerplatform.microsoft.com",
    "dev.teams.microsoft.com",
    "admin.teams.microsoft.com",
)
TOOL = re.compile(r"^mcp__.*(?:navigate|preview_start)$")
REASON = ("This opens a Microsoft tenant admin portal ({host}). Rule R6 (.claude/constraints/copilot-tenant.md): "
          "the owner makes every admin-center, Entra, Azure, Copilot Studio and Teams Developer Portal change; a "
          "session writes the steps and asks for a screenshot. Allow only if the owner wants this page opened now.")


def admin_host(url):
    """The matching admin host for `url`, or None."""
    if not isinstance(url, str):
        return None
    url = url.strip()
    if not url or url.lower() in ("back", "forward"):
        return None
    if "://" not in url:
        url = "https://" + url
    host = (urlsplit(url).hostname or "").lower().rstrip(".")
    for admin in ADMIN_HOSTS:
        if host == admin or host.endswith("." + admin):
            return admin
    return None


def main():
    try:
        event = json.load(sys.stdin)
    except Exception:
        return 0
    try:
        if not TOOL.match(str(event.get("tool_name", ""))):
            return 0
        host = admin_host((event.get("tool_input") or {}).get("url"))
    except Exception:
        return 0
    if not host:
        return 0
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse",
                                             "permissionDecision": "ask",
                                             "permissionDecisionReason": REASON.format(host=host)}}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
