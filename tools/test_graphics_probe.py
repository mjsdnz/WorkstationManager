import os
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

from graphics_probe import inspect, parse_vulkan_summary
from workstation_mcp import summarize


SUMMARY = """Devices:
GPU0:
    apiVersion = 1.2.354
    deviceName = WSL GPU
    driverName = Dozen
GPU1:
    deviceName = incomplete
"""


class GraphicsProbeTest(unittest.TestCase):
    def test_parses_individual_device_capabilities(self):
        self.assertEqual(parse_vulkan_summary(SUMMARY), [
            {"name": "WSL GPU", "api_version": "1.2.354", "driver": "Dozen"},
        ])

    def test_wsl_and_windows_devices_are_reported_independently(self):
        def capture(command, **kwargs):
            if command[0] == "findmnt":
                output = "9p\n"
            elif command[0] == "vulkaninfo.exe":
                output = SUMMARY.replace("Dozen", "NVIDIA").replace("1.2.354", "1.4.357")
            else:
                output = SUMMARY
            return subprocess.CompletedProcess(command, 0, stdout=output, stderr="")

        with patch.dict(os.environ, {"WSL_DISTRO_NAME": "test"}), \
             patch("graphics_probe.shutil.which", side_effect=lambda executable: None if executable == "glslc" else executable), \
             patch("graphics_probe.subprocess.run", side_effect=capture), \
             patch("graphics_probe.wslg_sockets", return_value={"wayland_socket": True, "x11_socket": False}):
            data = inspect(Path("."), "Linux", 5)

        self.assertEqual(data["filesystem"]["kind"], "windows_mount")
        self.assertEqual(data["wslg"]["status"], "detected")
        self.assertFalse(data["tools"]["glslc"])
        self.assertEqual(data["linux_vulkan"]["devices"][0]["driver"], "Dozen")
        self.assertEqual(data["windows_vulkan"]["devices"][0]["api_version"], "1.4.357")
        result = dict.fromkeys(("version", "operation", "profile", "system", "status", "exit_code", "build_dir"))
        result.update(graphics=data, tools={}, steps=[])
        self.assertEqual(summarize(result)["graphics"], data)
