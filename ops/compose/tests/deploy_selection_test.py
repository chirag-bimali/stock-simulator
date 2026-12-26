from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[3]
WORKFLOW = (ROOT / ".github/workflows/deploy-apps.yml").read_text()
SCRIPT = (ROOT / "ops/compose/update-apps.sh").read_text()


class DeploySelectionTests(unittest.TestCase):
    def test_workflow_serializes_without_cancelling_and_resolves_current_main(self):
        self.assertIn("cancel-in-progress: false", WORKFLOW)
        self.assertIn("commits/main", WORKFLOW)
        self.assertIn("head_sha", WORKFLOW)
        self.assertIn("actions: read", WORKFLOW)
        self.assertIn("workflow_runs", WORKFLOW)
        self.assertIn("sha-${REVISION}", WORKFLOW)

    def test_script_guards_before_and_after_deploy_and_checks_exact_images(self):
        self.assertIn("EXPECTED_SHA", SCRIPT)
        self.assertGreaterEqual(SCRIPT.count("assert_current_main"), 3)
        self.assertIn("docker inspect -f '{{.Image}}'", SCRIPT)
        self.assertIn("sha-${EXPECTED_SHA}", SCRIPT)
        self.assertIn("superseded", SCRIPT.lower())
        self.assertLess(SCRIPT.index("assert_current_main\ncompose up"), SCRIPT.index("compose up"))
        self.assertGreater(SCRIPT.rindex("assert_current_main"), SCRIPT.index("for path in /api/ready"))


if __name__ == "__main__":
    unittest.main()
