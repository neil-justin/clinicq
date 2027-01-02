import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


class ProductionDeployWorkflowTests(unittest.TestCase):
    def workflow(self, name):
        return (ROOT / ".github/workflows" / name).read_text(encoding="utf-8")

    def test_merge_deploy_stops_at_staging(self):
        workflow = self.workflow("deploy.yml")
        self.assertNotIn("  production:", workflow)
        self.assertNotIn("PRODUCTION_URL", workflow)
        self.assertIn("  staging:", workflow)

    def test_production_deploy_is_manual_and_checks_staging(self):
        workflow = self.workflow("deploy-api-production.yml")
        self.assertIn("workflow_dispatch:", workflow)
        self.assertIn("name: production", workflow)
        self.assertIn("STAGING_URL", workflow)
        self.assertIn("staging_version", workflow)
        self.assertIn("scripts/deploy_check.py verify", workflow)

    def test_web_merge_deploys_staging_and_dispatch_deploys_production(self):
        workflow = self.workflow("web.yml")
        self.assertIn("workflow_dispatch:", workflow)
        self.assertIn("if: github.event_name == 'push' && github.ref == 'refs/heads/main'", workflow)
        self.assertIn("if: github.event_name == 'workflow_dispatch'", workflow)
        self.assertIn("git merge-base --is-ancestor", workflow)


if __name__ == "__main__":
    unittest.main()
