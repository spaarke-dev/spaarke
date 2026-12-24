"""The Console is published only by a manual start: a merge to master builds it and deploys nothing."""
import unittest
from pathlib import Path

import yaml

WORKFLOW = Path(__file__).resolve().parents[3] / ".github" / "workflows" / "deploy-spaarke-ai.yml"


def problems(workflow):
    """Jobs that hold an environment (they publish) and could run for another event than a manual start."""
    return [name for name, job in workflow["jobs"].items() if "environment" in job
            and not str(job.get("if", "")).startswith("github.event_name == 'workflow_dispatch' && ")
            or "environment" in job and "||" in str(job.get("if", ""))]


class ConsolePublish(unittest.TestCase):
    def setUp(self):
        self.workflow = yaml.safe_load(WORKFLOW.read_text(encoding="utf-8"))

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


if __name__ == "__main__":
    unittest.main()
