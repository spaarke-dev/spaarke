"""The Console and the Office add-ins are published only by a manual start: a merge to master builds and publishes nothing."""
import os
import shlex
import subprocess
import unittest
from pathlib import Path

import yaml

WORKFLOWS = Path(__file__).resolve().parents[3] / ".github" / "workflows"
MANUAL = "github.event_name == 'workflow_dispatch'"
SWA_UPLOAD = "azure/static-web-apps-deploy@"
VALIDATED = "${{ steps.commit.outputs.sha }}"


def bash():
    """Git's bash on Windows, where a bare `bash` can be the WSL launcher."""
    if os.name != "nt":
        return "bash"
    exec_path = subprocess.run(["git", "--exec-path"], capture_output=True, text=True, check=True).stdout.strip()
    return str(Path(exec_path).parents[2] / "bin" / "bash.exe")


def load(name):
    return yaml.safe_load((WORKFLOWS / name).read_text(encoding="utf-8"))


def uploads_to_a_site(job):
    return any(str(step.get("uses", "")).lower().startswith(SWA_UPLOAD) for step in job.get("steps", []))


def problems(workflow):
    """Jobs that publish (they hold an environment or upload to a site) and could run for another event than a manual start."""
    found = []
    for name, job in workflow["jobs"].items():
        condition = str(job.get("if", ""))
        manual_only = (condition == MANUAL or condition.startswith(MANUAL + " && ")) and "||" not in condition
        if ("environment" in job or uploads_to_a_site(job)) and not manual_only:
            found.append(name)
    return found


def commit_problems(workflow):
    """Ways the add-ins workflow could build or ship a commit that the master check did not pass."""
    found = []
    if not workflow[True]["workflow_dispatch"]["inputs"].get("commit_sha", {}).get("required"):
        found.append("commit_sha is not required")
    build = workflow["jobs"]["build"]
    check, checkout = build["steps"][0], build["steps"][1]
    if check.get("id") != "commit" or "if" in check or "continue-on-error" in check:
        found.append("the check is not the first step, or it can be passed over")
    if check.get("env", {}).get("COMMIT_SHA") != "${{ inputs.commit_sha }}" or "${{" in check.get("run", ""):
        found.append("the input does not reach the script through env only")
    if not str(checkout.get("uses", "")).startswith("actions/checkout@") or checkout.get("with", {}).get("ref") != VALIDATED:
        found.append("the step after the check does not check out the validated commit")
    if sum(str(step.get("uses", "")).startswith("actions/checkout@") for step in build["steps"]) != 1:
        found.append("the build checks out more than once")
    if build.get("outputs", {}).get("sha") != VALIDATED:
        found.append("the build does not hand the validated commit on")
    deploy = workflow["jobs"]["deploy"]
    if any(step.get("with", {}).get("ref") != "${{ needs.build.outputs.sha }}"
           for step in deploy["steps"] if str(step.get("uses", "")).startswith("actions/checkout@")):
        found.append("deploy checks out another commit")
    return found


class ConsolePublish(unittest.TestCase):
    def setUp(self):
        self.workflow = load("deploy-spaarke-ai.yml")

    def test_a_merge_builds_and_publishes_nothing(self):
        self.assertEqual(problems(self.workflow), [])
        self.assertEqual([name for name, job in self.workflow["jobs"].items() if "environment" in job], ["deploy-dev", "deploy-production"])
        self.assertIn("push", self.workflow[True])  # YAML reads the key `on` as True
        self.assertNotIn("if", self.workflow["jobs"]["build"])

    def test_a_publish_on_push_is_found(self):
        for condition in (None, "github.event_name == 'push'",
                          "github.event_name == 'workflow_dispatch' && inputs.environment == 'dev' || github.event_name == 'push'"):
            self.workflow["jobs"]["deploy-dev"]["if"] = condition
            self.assertEqual(problems(self.workflow), ["deploy-dev"])


class AddinsPublish(unittest.TestCase):
    def setUp(self):
        self.workflow = load("deploy-office-addins.yml")
        self.jobs = self.workflow["jobs"]

    def test_a_merge_builds_and_uploads_nothing(self):
        self.assertEqual(problems(self.workflow), [])
        self.assertEqual([name for name, job in self.jobs.items() if uploads_to_a_site(job)], ["deploy"])
        self.assertEqual([name for name, job in self.jobs.items() if "environment" in job], ["deploy"])
        self.assertEqual(self.workflow[True]["push"]["branches"], ["master"])
        self.assertNotIn("if", self.jobs["build"])
        self.assertEqual(self.jobs["deploy"]["needs"], "build")

    def test_an_upload_on_push_is_found(self):
        for condition in (None, "github.event_name == 'push'", "github.event_name != 'pull_request'",
                          MANUAL + " || github.event_name == 'push'"):
            self.jobs["deploy"]["if"] = condition
            self.assertEqual(problems(self.workflow), ["deploy"], condition)

    def test_an_upload_from_the_build_job_is_found(self):
        self.jobs["build"]["steps"].append(self.jobs["deploy"]["steps"][-1])
        self.assertEqual(problems(self.workflow), ["build"])

    def test_an_upload_without_an_environment_is_found(self):
        del self.jobs["deploy"]["environment"], self.jobs["deploy"]["if"]
        self.assertEqual(problems(self.workflow), ["deploy"])


class AddinsCommit(unittest.TestCase):
    def setUp(self):
        self.workflow = load("deploy-office-addins.yml")
        self.build = self.workflow["jobs"]["build"]["steps"]

    def test_only_the_checked_commit_is_built_and_shipped(self):
        self.assertEqual(commit_problems(self.workflow), [])

    def test_a_checkout_before_the_check_is_found(self):
        self.build[0], self.build[1] = self.build[1], self.build[0]
        self.assertTrue(commit_problems(self.workflow))

    def test_a_checkout_of_another_commit_is_found(self):
        del self.build[1]["with"]["ref"]
        self.assertEqual(commit_problems(self.workflow), ["the step after the check does not check out the validated commit"])

    def test_an_input_written_into_the_script_is_found(self):
        self.build[0]["run"] += 'echo "${{ inputs.commit_sha }}"\n'
        self.assertEqual(commit_problems(self.workflow), ["the input does not reach the script through env only"])


ON_MASTER, MASTER_HEAD, BRANCH_ONLY, AHEAD_OF_MASTER, UNKNOWN = "a" * 40, "b" * 40, "c" * 40, "d" * 40, "e" * 40


class AddinsCommitCheckScript(unittest.TestCase):
    """The check's own script, run with a fake `gh` that answers only the compare call of each commit with master."""

    def run_check(self, commit_sha, event="workflow_dispatch"):
        script = load("deploy-office-addins.yml")["jobs"]["build"]["steps"][0]["run"]
        answers = "".join(f'"repos/o/r/compare/{sha}...refs/heads/master?per_page=1") echo {status} ;; '
                          for sha, status in ((ON_MASTER, "ahead"), (MASTER_HEAD, "identical"),
                                              (BRANCH_ONLY, "diverged"), (AHEAD_OF_MASTER, "behind")))
        settings = {"GITHUB_EVENT_NAME": event, "GITHUB_SHA": "f" * 40, "REPO": "o/r", "COMMIT_SHA": commit_sha}
        prologue = "".join(f"{key}={shlex.quote(value)}\n" for key, value in settings.items())
        prologue += 'GITHUB_OUTPUT=$(mktemp); GITHUB_STEP_SUMMARY=$(mktemp)\n'
        prologue += f'gh() {{ case "$2" in {answers}*) return 1 ;; esac; }}\n'
        prologue += "trap 'cat \"$GITHUB_OUTPUT\" \"$GITHUB_STEP_SUMMARY\"' EXIT\n"
        # Bytes, so that Windows does not turn the script's line ends into CRLF.
        result = subprocess.run([bash(), "-s"], input=(prologue + script).encode(), capture_output=True, timeout=60)
        return result.returncode, result.stdout.decode(), result.stderr.decode()

    def test_a_commit_on_master_is_accepted_and_shown(self):
        for sha in (ON_MASTER, MASTER_HEAD):
            code, out, err = self.run_check(sha)
            self.assertEqual(code, 0, err)
            self.assertIn(f"sha={sha}\n", out)
            self.assertIn(f"**Commit built:** `{sha}`", out)

    def test_any_other_value_is_refused(self):
        for value in (BRANCH_ONLY, AHEAD_OF_MASTER, UNKNOWN, ON_MASTER[:7], "", ON_MASTER.upper(), "master",
                      "$(echo INJECTED >&2)", ON_MASTER + "; echo INJECTED", ON_MASTER + "\nINJECTED"):
            code, out, err = self.run_check(value)
            self.assertEqual(code, 1, repr(value) + err)
            self.assertIn("::error::", out, repr(value))
            self.assertNotIn("sha=", out, repr(value))
            self.assertNotIn("INJECTED", out + err, repr(value))

    def test_a_push_builds_the_pushed_commit(self):
        code, out, err = self.run_check("", event="push")
        self.assertEqual(code, 0, err)
        self.assertIn("sha=" + "f" * 40 + "\n", out)


if __name__ == "__main__":
    unittest.main()
