import json
import shutil
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
NODE = shutil.which("node")


@unittest.skipUnless(NODE, "node is required to test the OpenCode plugin")
class GuardrailPluginTests(unittest.TestCase):
    def run_plugin_check(self, file_path: str) -> dict:
        script = """
import plugin from './.opencode/plugins/index.js';
let before;
await plugin.setup({ directory: process.cwd(), tool: { hook: async (_event, handler) => { before = handler; } } });
try {
  await before({ tool: 'edit', input: { filePath: process.argv[1] }, sessionID: 'test', agent: 'test' });
  console.log(JSON.stringify({ allowed: true }));
} catch (error) {
  console.log(JSON.stringify({ allowed: false, message: error.message }));
}
"""
        result = subprocess.run(
            [NODE, "--input-type=module", "-e", script, file_path],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        return json.loads(result.stdout)

    def test_existing_screen_and_approved_team_screen_are_allowed(self):
        self.assertTrue(self.run_plugin_check("web/src/app/features/auth/login.ts")["allowed"])
        self.assertTrue(self.run_plugin_check("web/src/app/features/staff/team.html")["allowed"])

    def test_new_screen_is_blocked_without_approval_marker(self):
        result = self.run_plugin_check("web/src/app/features/staff/unapproved-screen.ts")
        self.assertFalse(result["allowed"])
        self.assertIn("UI mockup gate", result["message"])
        self.assertIn("design/screens/staff/unapproved-screen/approved.md", result["message"])
        self.assertTrue((ROOT / "design/screens/staff/team/approved.md").is_file())

    def test_protected_config_writes_stay_blocked(self):
        result = self.run_plugin_check(".env")
        self.assertFalse(result["allowed"])
        self.assertIn("protected config file", result["message"])


if __name__ == "__main__":
    unittest.main()
