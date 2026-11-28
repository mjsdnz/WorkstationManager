"""Contract tests for the workstation operation entry point."""

import json
from pathlib import Path
import sys
import tempfile
import unittest

from workstation import perform


class WorkstationContractTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.workspace = Path(temp.name)

    def write_profile(self, build, test=None, tool=sys.executable):
        profile = {"tools": [tool], "build": build, "test": test or build}
        (self.workspace / "workstation.json").write_text(
            json.dumps({"version": 1, "profiles": {"example": profile}}), encoding="utf-8"
        )

    def test_probe_and_test_before_build(self):
        self.write_profile([[sys.executable, "-c", "raise SystemExit(9)"]])
        probe = perform(self.workspace, "probe", "example", 10)
        self.assertEqual((probe["version"], probe["status"], probe["steps"]), (1, "ok", []))
        result = perform(self.workspace, "test", "example", 10)
        self.assertEqual((result["status"], result["exit_code"]), ("precondition_failed", None))

    def test_build_and_test_share_the_build_directory(self):
        create_dir = "from pathlib import Path; Path('{build_dir}').mkdir(parents=True)"
        check_dir = "from pathlib import Path; print(Path('{build_dir}').is_dir())"
        self.write_profile([[sys.executable, "-c", create_dir]], [[sys.executable, "-c", check_dir]])
        build = perform(self.workspace, "build", "example", 10)
        test = perform(self.workspace, "test", "example", 10)
        self.assertEqual((build["status"], test["status"]), ("ok", "ok"))
        self.assertEqual(build["build_dir"], test["build_dir"])
        self.assertEqual(test["steps"][0]["stdout"].strip(), "True")

    def test_command_failure_preserves_exit_code_and_stops(self):
        self.write_profile([[sys.executable, "-c", "raise SystemExit(7)"], [sys.executable, "--version"]])
        result = perform(self.workspace, "build", "example", 10)
        self.assertEqual((result["status"], result["exit_code"]), ("command_failed", 7))
        self.assertEqual([step["exit_code"] for step in result["steps"]], [7])

    def test_unknown_profile_and_missing_tool(self):
        missing_tool = "workstation-tool-intentionally-absent"
        self.write_profile([[missing_tool]], tool=missing_tool)
        unknown = perform(self.workspace, "probe", "../example", 10)
        missing = perform(self.workspace, "build", "example", 10)
        self.assertEqual(unknown["status"], "invalid_request")
        self.assertEqual((missing["status"], missing["steps"]), ("dependency_missing", []))

    def test_timeout_has_no_command_exit_code(self):
        self.write_profile([[sys.executable, "-c", "import time; time.sleep(5)"]])
        result = perform(self.workspace, "build", "example", 1)
        self.assertEqual((result["status"], result["exit_code"]), ("timeout", None))


if __name__ == "__main__":
    unittest.main()
