import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import shader_task


class ShaderTaskTest(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        self.source = root / "shader.comp"
        self.source.write_text("shader input", encoding="utf-8")
        self.output = root / "build"
        self.args = (self.source, "shader.comp", self.output, "glslc", "vulkan1.3")

    def tools(self, command, **kwargs):
        if command[0] == "glslc" and "--version" in command:
            return subprocess.CompletedProcess(command, 0, stdout="shaderc fixture\n")
        if command[0] == "glslc":
            self.assertIn("--target-env=vulkan1.3", command)
            Path(command[-1]).write_bytes(b"fixture SPIR-V")
        else:
            self.assertEqual(command[:3], ["spirv-val", "--target-env", "vulkan1.3"])
        return subprocess.CompletedProcess(command, 0)

    def test_records_validated_artifact_and_rejects_modification(self):
        with patch("shader_task.subprocess.run", side_effect=self.tools):
            report = shader_task.build(*self.args)
            self.assertEqual(shader_task.verify(*self.args), report)
            self.assertEqual(report["compiler_version"], "shaderc fixture")
            self.assertEqual(report["validation"], "passed")
            (self.output / report["artifact"]).write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "checksum"):
                shader_task.verify(*self.args)

    def test_failed_validation_keeps_previous_report(self):
        with patch("shader_task.subprocess.run", side_effect=self.tools):
            first = shader_task.build(*self.args)

        def invalid(command, **kwargs):
            if command[0] == "spirv-val":
                raise subprocess.CalledProcessError(1, command)
            return self.tools(command, **kwargs)

        self.source.write_text("edited input", encoding="utf-8")
        with patch("shader_task.subprocess.run", side_effect=invalid), self.assertRaises(subprocess.CalledProcessError):
            shader_task.build(*self.args)
        self.assertEqual(json.loads((self.output / shader_task.REPORT).read_text(encoding="utf-8")), first)
        self.assertTrue((self.output / first["artifact"]).is_file())
        with self.assertRaisesRegex(ValueError, "does not match"):
            shader_task.verify(*self.args)
