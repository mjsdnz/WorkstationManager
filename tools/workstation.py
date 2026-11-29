"""Run the project-defined workstation operations and emit a versioned JSON result."""

import argparse
import hashlib
import json
import locale
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tempfile
import time

from graphics_probe import inspect as inspect_graphics


OPERATIONS = ("probe", "build", "test")
OUTPUT_LIMIT = 8192


def string_list(value):
    return isinstance(value, list) and bool(value) and all(
        isinstance(item, str) and item and "\0" not in item for item in value
    )


def load_profile(workspace, name):
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,47}", name):
        raise ValueError("Invalid profile name")
    config = json.loads((workspace / "workstation.json").read_text(encoding="utf-8"))
    if not isinstance(config, dict) or type(config.get("version")) is not int or config["version"] != 1:
        raise ValueError("Expected workstation.json version 1")
    profiles = config.get("profiles")
    if not isinstance(profiles, dict) or name not in profiles:
        raise ValueError(f"Unknown profile: {name}")
    profile = profiles[name]
    if not isinstance(profile, dict) or not string_list(profile.get("tools")):
        raise ValueError("Profile must declare a nonempty list of tools")
    if "required_paths" in profile and not string_list(profile["required_paths"]):
        raise ValueError("required_paths must contain nonempty relative paths")
    if "graphics" in profile and type(profile["graphics"]) is not bool:
        raise ValueError("graphics must be a boolean")
    for operation in ("build", "test"):
        commands = profile.get(operation)
        if not isinstance(commands, list) or not commands or not all(string_list(argv) for argv in commands):
            raise ValueError(f"{operation} must contain nonempty argument arrays")
        if any(argv[0] not in profile["tools"] for argv in commands):
            raise ValueError(f"Each {operation} executable must be declared in tools")
    return profile


def workspace_path(workspace, path):
    candidate = Path(path)
    resolved = (workspace / candidate).resolve()
    if candidate.anchor or not resolved.is_relative_to(workspace) or resolved == workspace:
        raise ValueError("Configured path must resolve inside the workspace")
    return resolved


def target_suffix(system):
    distro = os.environ.get("WSL_DISTRO_NAME", "") if system == "Linux" else ""
    if not distro:
        return system.lower()
    name = distro.casefold()
    slug = re.sub(r"[^a-z0-9.-]+", "-", name).strip(".-")[:32] or "distro"
    digest = hashlib.sha256(name.encode("utf-8")).hexdigest()[:12]
    return f"linux-wsl-{slug}-{digest}"


def output_tail(stream):
    size = stream.seek(0, 2)
    stream.seek(max(0, size - OUTPUT_LIMIT))
    data = stream.read()
    try:
        body = data.decode("utf-8")
    except UnicodeDecodeError:
        body = data.decode(locale.getpreferredencoding(False), errors="replace")
    return ("[earlier output omitted]\n" if size > OUTPUT_LIMIT else "") + body


def perform(workspace, operation, profile_name, timeout):
    system = platform.system()
    result = {
        "version": 1,
        "operation": operation,
        "profile": profile_name,
        "system": system,
        "status": "invalid_request",
        "exit_code": None,
        "build_dir": None,
        "tools": {},
        "steps": [],
        "message": "",
    }
    try:
        workspace = workspace.resolve()
        profile = load_profile(workspace, profile_name)
        build_dir = Path("build") / "workstation" / f"{profile_name}-{target_suffix(system)}"
        resolved_build_dir = workspace_path(workspace, build_dir)
        result["build_dir"] = build_dir.as_posix()
        missing_paths = [path for path in profile.get("required_paths", [])
                         if not workspace_path(workspace, path).exists()]
    except PermissionError as error:
        return dict(result, status="permission_denied", message=str(error))
    except (OSError, RuntimeError, ValueError) as error:
        return dict(result, message=str(error))

    # Resolve executable paths once. The project file supplies the argument arrays.
    resolved_tools = {name: shutil.which(name) for name in profile["tools"]}
    result["tools"] = {name: path is not None for name, path in resolved_tools.items()}
    if operation == "probe" and profile.get("graphics", False):
        result["graphics"] = inspect_graphics(workspace, system, timeout)
    missing = [name for name, path in resolved_tools.items() if path is None]
    if missing or missing_paths:
        problems = []
        if missing:
            problems.append("Tools missing from PATH: " + ", ".join(missing))
        if missing_paths:
            problems.append("Workspace files missing: " + ", ".join(missing_paths))
        return dict(result, status="dependency_missing", message="\n".join(problems))
    if operation == "probe":
        return dict(result, status="ok")
    if operation == "test" and not resolved_build_dir.is_dir():
        return dict(result, status="precondition_failed", message="Run build with the same profile first")

    deadline = time.monotonic() + timeout
    for arguments in profile[operation]:
        argv = [arguments[0], *(arg.replace("{build_dir}", build_dir.as_posix()) for arg in arguments[1:])]
        command = [str(Path(resolved_tools[argv[0]]).absolute()), *argv[1:]]
        step = {"argv": argv, "exit_code": None, "stdout": "", "stderr": ""}
        result["steps"].append(step)
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return dict(result, status="timeout", message="Operation exceeded its time limit")
        try:
            with tempfile.TemporaryFile() as stdout, tempfile.TemporaryFile() as stderr:
                try:
                    completed = subprocess.run(
                        command, cwd=workspace, stdin=subprocess.DEVNULL,
                        stdout=stdout, stderr=stderr, timeout=remaining, check=False,
                    )
                finally:
                    step["stdout"] = output_tail(stdout)
                    step["stderr"] = output_tail(stderr)
        except subprocess.TimeoutExpired:
            return dict(result, status="timeout", message="Operation exceeded its time limit")
        except PermissionError as error:
            return dict(result, status="permission_denied", message=str(error))
        except OSError as error:
            return dict(result, status="launch_failed", message=str(error))

        step["exit_code"] = completed.returncode
        if completed.returncode:
            return dict(result, status="command_failed", exit_code=completed.returncode)

    return dict(result, status="ok", exit_code=0)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=OPERATIONS)
    parser.add_argument("--profile", required=True)
    parser.add_argument("--workspace", type=Path, default=Path.cwd())
    parser.add_argument("--timeout", type=int, default=300, help="operation timeout in seconds")
    args = parser.parse_args()
    if args.timeout < 1:
        parser.error("--timeout must be a positive integer")
    result = perform(args.workspace, args.operation, args.profile, args.timeout)
    print(json.dumps(result))
    return 0 if result["status"] == "ok" else 1


if __name__ == "__main__":
    raise SystemExit(main())
