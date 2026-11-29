"""Exercise the MCP adapter over a real stdio connection."""

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SERVER = Path(__file__).with_name("workstation_mcp.py").resolve()


def request(request_id, method, **params):
    return {"jsonrpc": "2.0", "id": request_id, "method": method, "params": params}


class WorkstationMcpTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.workspace = Path(temp.name)
        profile = {
            "tools": [sys.executable],
            "build": [[sys.executable, "-c", "from pathlib import Path; Path('{build_dir}').mkdir(parents=True)"]],
            "test": [[sys.executable, "-c", "print('local diagnostic'); raise SystemExit(3)"]],
        }
        config = {"version": 1, "profiles": {"example": profile, "hidden": profile}}
        (self.workspace / "workstation.json").write_text(json.dumps(config), encoding="utf-8")

    def exchange(self, requests, *args, version="2025-11-25"):
        messages = [
            request(1, "initialize", protocolVersion=version, capabilities={},
                    clientInfo={"name": "test", "version": "1"}),
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            *requests,
        ]
        completed = subprocess.run(
            [sys.executable, "-B", str(SERVER), "--workspace", str(self.workspace), "--profile", "example", *args],
            input="\n".join(map(json.dumps, messages)) + "\n", text=True,
            capture_output=True, timeout=15, check=True,
        )
        self.assertEqual(completed.stderr, "")
        return [json.loads(line) for line in completed.stdout.splitlines()]

    def test_advertises_and_runs_the_configured_tools(self):
        initialized, catalog, probe, build, test = self.exchange([
            request(2, "tools/list"),
            request(3, "tools/call", name="probe", arguments={"profile": "example"}),
            request(4, "tools/call", name="build", arguments={"profile": "example"}),
            request(5, "tools/call", name="test", arguments={"profile": "example"}),
        ])
        self.assertEqual(initialized["result"]["protocolVersion"], "2025-11-25")
        self.assertEqual([tool["name"] for tool in catalog["result"]["tools"]], ["probe", "build", "test"])
        self.assertEqual(probe["result"]["structuredContent"]["status"], "ok")
        summary = build["result"]["structuredContent"]
        self.assertEqual((summary["version"], summary["status"], summary["exit_code"]), (1, "ok", 0))
        self.assertTrue((self.workspace / summary["build_dir"]).is_dir())
        self.assertTrue(test["result"]["isError"])
        failure = test["result"]["structuredContent"]
        self.assertEqual((failure["status"], failure["steps"]), ("command_failed", [{"exit_code": 3}]))
        self.assertEqual(json.loads(test["result"]["content"][0]["text"]), failure)
        self.assertNotIn("local diagnostic", json.dumps(test))

    def test_opt_in_verify_exposes_safe_stage_diagnostics(self):
        _, catalog, verify = self.exchange([
            request(2, "tools/list"),
            request(3, "tools/call", name="verify", arguments={"profile": "example"}),
        ], "--enable-verify")
        self.assertEqual(catalog["result"]["tools"][-1]["name"], "verify")
        result = verify["result"]["structuredContent"]
        self.assertEqual([stage["operation"] for stage in result["stages"]], ["probe", "build", "test"])
        self.assertEqual(result["diagnostics"], [dict(code="command_nonzero", action="review_step_log", operation="test", step=1)])
        self.assertNotIn("local diagnostic", json.dumps(verify))

    def test_probe_only_rejects_other_profiles_operations_and_arguments(self):
        initialized, catalog, valid, *rejected = self.exchange([
            request(2, "tools/list"),
            request(3, "tools/call", name="probe", arguments={"profile": "example"}),
            request(4, "tools/call", name="probe", arguments={"profile": "hidden"}),
            request(5, "tools/call", name="build", arguments={"profile": "example"}),
            request(6, "tools/call", name="probe", arguments={"profile": "example", "cwd": ".."}),
            request(7, "tools/call", name="verify", arguments={"profile": "example"}),
        ], "--probe-only", "--enable-verify", version="2025-03-26")
        self.assertEqual(initialized["result"]["protocolVersion"], "2025-03-26")
        self.assertEqual([tool["name"] for tool in catalog["result"]["tools"]], ["probe"])
        self.assertEqual(json.loads(valid["result"]["content"][0]["text"])["status"], "ok")
        self.assertNotIn("structuredContent", valid["result"])
        self.assertEqual([reply["error"]["code"] for reply in rejected], [-32602, -32602, -32602, -32602])
        self.assertFalse((self.workspace / "build").exists())


if __name__ == "__main__":
    unittest.main()
