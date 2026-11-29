"""Read-only diagnostics for a project's optional graphics workload."""

import os
from pathlib import Path
import re
import shutil
import subprocess
import time


TOOLS = ("slangc", "glslc", "spirv-as", "spirv-val", "clang-cl", "lld-link", "xwin")
DEVICE_KEYS = {"deviceName": "name", "driverName": "driver", "apiVersion": "api_version"}


def parse_vulkan_summary(output):
    devices = []
    device = None
    for line in output.splitlines():
        content = line.strip()
        if re.fullmatch(r"GPU[0-9]+:", content):
            device = {}
            devices.append(device)
        elif device is not None:
            key, sep, value = content.partition("=")
            key = key.strip()
            if sep and key in DEVICE_KEYS:
                device[DEVICE_KEYS[key]] = "".join(c for c in value.strip() if c.isprintable())[:160]
    return [device for device in devices if device.get("name") and device.get("api_version")][:16]


def wslg_sockets():
    runtime = os.environ.get("XDG_RUNTIME_DIR")
    display = os.environ.get("WAYLAND_DISPLAY")
    wayland = bool(runtime and display and (Path(runtime) / display).is_socket())
    return {"wayland_socket": wayland, "x11_socket": Path("/tmp/.X11-unix/X0").is_socket()}


def inspect(workspace, system, timeout):
    wsl = system == "Linux" and bool(os.environ.get("WSL_DISTRO_NAME"))
    deadline = time.monotonic() + min(timeout, 20)

    def run(tool, *args):
        path = shutil.which(tool)
        if path is None:
            return "tool_missing", ""
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return "timeout", ""
        try:
            result = subprocess.run([path, *args], stdin=subprocess.DEVNULL, capture_output=True,
                                    encoding="utf-8", errors="replace", timeout=min(7, remaining))
        except subprocess.TimeoutExpired:
            return "timeout", ""
        except OSError:
            return "launch_failed", ""
        return ("ok" if result.returncode == 0 else "command_failed"), result.stdout

    def vulkan(executable):
        status, output = run(executable, "--summary")
        devices = parse_vulkan_summary(output) if status == "ok" else []
        return {"status": "no_devices" if status == "ok" and not devices else status, "devices": devices}

    filesystem = {"status": "not_applicable", "type": None, "kind": None}
    if system == "Linux":
        status, output = run("findmnt", "--noheadings", "--output", "FSTYPE", "--target", str(workspace))
        fs_type = output.strip() if status == "ok" else ""
        kind = "windows_mount" if fs_type in ("9p", "drvfs") and wsl else (
            "linux_local" if fs_type in ("ext4", "xfs", "btrfs", "tmpfs") else "other")
        filesystem = {"status": status, "type": fs_type or None, "kind": kind if fs_type else None}

    sockets = wslg_sockets() if wsl else {"wayland_socket": False, "x11_socket": False}
    return {
        "filesystem": filesystem,
        "tools": {tool: shutil.which(tool) is not None for tool in TOOLS},
        "wslg": {"status": ("detected" if any(sockets.values()) else "not_detected") if wsl else "not_applicable",
                 **sockets},
        "linux_vulkan": vulkan("vulkaninfo") if system == "Linux" else {"status": "not_applicable", "devices": []},
        "windows_vulkan": vulkan("vulkaninfo.exe") if wsl or system == "Windows" else {"status": "not_applicable", "devices": []},
    }
