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

    def test_web_merge_only_deploys_staging(self):
        workflow = self.workflow("web.yml")
        self.assertNotIn("workflow_dispatch:", workflow)
        self.assertIn("if: github.event_name == 'push' && github.ref == 'refs/heads/main'", workflow)
        self.assertIn("environment: staging", workflow)
        self.assertNotIn("environment: production", workflow)
        self.assertIn("npx wrangler deploy --name web-staging", workflow)

    def test_production_promotion_is_one_manual_workflow(self):
        promote = self.workflow("promote.yml")
        self.assertIn("workflow_dispatch:", promote)
        self.assertNotIn("  push:", promote)
        self.assertIn("type: choice", promote)
        self.assertIn("default: all", promote)
        for option in ("all", "api", "web"):
            self.assertIn(f"          - {option}", promote)
        self.assertNotIn("inputs.sha", promote)
        self.assertFalse(
            (ROOT / ".github/workflows/deploy-api-production.yml").exists()
        )

    def test_api_promotion_resolves_and_verifies_the_staging_commit(self):
        promote = self.workflow("promote.yml")
        self.assertIn("if: inputs.component != 'web'", promote)
        self.assertIn('curl -fsS --connect-timeout 5 --max-time 30 "${STAGING_URL%/}/health/ready"', promote)
        self.assertIn("git merge-base --is-ancestor", promote)
        self.assertIn('docker manifest inspect "${GHCR_IMAGE}:${staging_version}"', promote)
        self.assertIn("scripts/deploy_check.py verify", promote)
        self.assertIn("    environment:\n      name: production", promote)

    def test_web_promotion_uses_the_last_staging_deploy_commit(self):
        promote = self.workflow("promote.yml")
        self.assertIn("if: inputs.component != 'api'", promote)
        self.assertIn("actions/workflows/web.yml/runs?branch=main&event=push&status=success", promote)
        self.assertIn("actions: read", promote)
        self.assertIn("git checkout --detach", promote)
        self.assertIn('npx wrangler deploy --var API_ORIGIN:"$WEB_API_ORIGIN"', promote)


if __name__ == "__main__":
    unittest.main()
