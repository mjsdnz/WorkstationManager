"""Contract tests for the workstation operation entry point."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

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
        self.assertEqual(result["diagnostics"], [dict(code="command_nonzero", action="review_step_log", operation="build", step=1)])

    def test_cli_lists_profiles_and_returns_structured_argument_errors(self):
        self.write_profile([[sys.executable, "--version"]])
        cli = [sys.executable, "-B", str(Path(__file__).with_name("workstation.py")), "--workspace", str(self.workspace)]
        listed = subprocess.run(cli + ["profiles"], capture_output=True, text=True, check=True)
        self.assertEqual(json.loads(listed.stdout)["profiles"], ["example"])
        invalid = subprocess.run(cli + ["build"], capture_output=True, text=True)
        self.assertEqual(invalid.returncode, 2)
        self.assertEqual(json.loads(invalid.stdout)["diagnostics"][0]["code"], "invalid_arguments")

    def test_verify_stops_before_test_after_failed_build(self):
        self.write_profile([[sys.executable, "-c", "raise SystemExit(17)"]])
        result = perform(self.workspace, "verify", "example", 10)
        self.assertEqual((result["status"], result["exit_code"], result["skipped"]), ("command_failed", 17, ["test"]))
        self.assertEqual([step["operation"] for step in result["stages"]], ["probe", "build"])
        self.assertEqual(result["diagnostics"][0]["operation"], "build")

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

    def test_required_paths_are_checked_by_probe_and_build(self):
        self.write_profile([[sys.executable, "-c", "raise SystemExit(8)"]])
        manifest = self.workspace / "workstation.json"
        config = json.loads(manifest.read_text(encoding="utf-8"))
        config["profiles"]["example"]["required_paths"] = ["external/dependency.hpp"]
        manifest.write_text(json.dumps(config), encoding="utf-8")
        for operation in ("probe", "build"):
            result = perform(self.workspace, operation, "example", 10)
            self.assertEqual((result["status"], result["steps"]), ("dependency_missing", []))
            self.assertIn("external/dependency.hpp", result["message"])
            self.assertEqual(result["diagnostics"], [dict(code="required_files_missing", action="restore_project_files", operation=operation, count=1)])
        (self.workspace / "external").mkdir()
        (self.workspace / "external/dependency.hpp").touch()
        self.assertEqual(perform(self.workspace, "probe", "example", 10)["status"], "ok")

    def test_wsl_distributions_do_not_reuse_build_results(self):
        create = "from pathlib import Path; Path('{build_dir}').mkdir(parents=True)"
        self.write_profile([[sys.executable, "-c", create]])
        with patch("workstation.platform.system", return_value="Linux"):
            with patch.dict(os.environ, {"WSL_DISTRO_NAME": "Arch Linux"}):
                arch = perform(self.workspace, "build", "example", 10)
            with patch.dict(os.environ, {"WSL_DISTRO_NAME": "Arch-Linux"}):
                other = perform(self.workspace, "test", "example", 10)
        self.assertEqual(arch["status"], "ok")
        self.assertEqual(other["status"], "precondition_failed")
        self.assertNotEqual(arch["build_dir"], other["build_dir"])


if __name__ == "__main__":
    unittest.main()
