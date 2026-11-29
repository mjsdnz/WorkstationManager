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
import signal
import subprocess
import sys
import tempfile
import threading
import time

from graphics_probe import inspect as inspect_graphics


OPERATIONS = ("probe", "build", "test")
COMMANDS = ("profiles", *OPERATIONS, "verify")
OUTPUT_LIMIT = 8192
PROFILE_NAME = r"[a-z0-9][a-z0-9-]{0,47}"


def new_result(system, operation, profile):
    return {
        "version": 1, "operation": operation, "profile": profile, "system": system,
        "status": "invalid_request", "exit_code": None, "build_dir": None,
        "tools": {}, "steps": [], "message": "", "diagnostics": [],
    }


def failure(result, status, code, action, message, *, step=None, count=None, exit_code=None):
    diagnostic = {"code": code, "action": action, "operation": result["operation"]}
    if step is not None:
        diagnostic["step"] = step
    if count is not None:
        diagnostic["count"] = count
    return dict(result, status=status, exit_code=exit_code, message=message, diagnostics=[diagnostic])


def string_list(value):
    return isinstance(value, list) and bool(value) and all(
        isinstance(item, str) and item and "\0" not in item for item in value
    )


def read_profiles(workspace):
    config = json.loads((workspace / "workstation.json").read_text(encoding="utf-8"))
    if not isinstance(config, dict) or type(config.get("version")) is not int or config["version"] != 1:
        raise ValueError("Expected workstation.json version 1")
    profiles = config.get("profiles")
    if not isinstance(profiles, dict):
        raise ValueError("Expected a profile object in workstation.json")
    return profiles


def load_profile(workspace, name):
    if not isinstance(name, str) or not re.fullmatch(PROFILE_NAME, name):
        raise ValueError("Invalid profile name")
    profiles = read_profiles(workspace)
    if name not in profiles:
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


class CommandCancelled(Exception):
    pass


def run_command(command, workspace, stdout, stderr, remaining, cancelled):
    if os.name != "posix":
        return subprocess.run(command, cwd=workspace, stdin=subprocess.DEVNULL, stdout=stdout,
                              stderr=stderr, timeout=remaining, check=False).returncode

    deadline = time.monotonic() + remaining
    with subprocess.Popen(command, cwd=workspace, stdin=subprocess.DEVNULL, stdout=stdout,
                          stderr=stderr, start_new_session=True) as process:
        try:
            if cancelled is None:
                return process.wait(timeout=remaining)
            while True:
                if cancelled.is_set():
                    raise CommandCancelled()
                left = deadline - time.monotonic()
                if left <= 0:
                    raise subprocess.TimeoutExpired(command, remaining)
                try:
                    return process.wait(timeout=min(left, 0.1))
                except subprocess.TimeoutExpired:
                    continue
        except (CommandCancelled, subprocess.TimeoutExpired, KeyboardInterrupt):
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            process.wait()
            raise


def perform(workspace, operation, profile_name, timeout, cancelled=None):
    system = platform.system()
    result = new_result(system, operation, profile_name)
    if operation not in COMMANDS or timeout < 1:
        return failure(result, "invalid_request", "invalid_arguments", "check_arguments", "Invalid operation or timeout")
    if operation == "verify":
        stages = []
        for stage in OPERATIONS:
            outcome = perform(workspace, stage, profile_name, timeout, cancelled)
            stages.append(outcome)
            if outcome["status"] != "ok":
                break
        return dict(outcome, operation="verify", stages=stages, skipped=list(OPERATIONS[len(stages):]))
    try:
        workspace = workspace.resolve()
        if operation == "profiles":
            profiles = sorted(name for name in read_profiles(workspace) if re.fullmatch(PROFILE_NAME, name))
            return dict(result, status="ok", profiles=profiles)
        profile = load_profile(workspace, profile_name)
    except PermissionError as error:
        return failure(result, "permission_denied", "workspace_access_denied", "check_permissions", str(error))
    except FileNotFoundError:
        return failure(result, "invalid_request", "manifest_missing", "select_workspace", "workstation.json was not found")
    except (OSError, RuntimeError, ValueError) as error:
        return failure(result, "invalid_request", "invalid_configuration", "check_configuration", str(error))

    try:
        build_dir = Path("build") / "workstation" / f"{profile_name}-{target_suffix(system)}"
        resolved_build_dir = workspace_path(workspace, build_dir)
        result["build_dir"] = build_dir.as_posix()
        missing_paths = [path for path in profile.get("required_paths", [])
                         if not workspace_path(workspace, path).exists()]
    except PermissionError as error:
        return failure(result, "permission_denied", "workspace_access_denied", "check_permissions", str(error))
    except (OSError, RuntimeError, ValueError) as error:
        return failure(result, "invalid_request", "invalid_workspace_path", "check_configuration", str(error))

    # Resolve executable paths once. The project file supplies the argument arrays.
    resolved_tools = {name: shutil.which(name) for name in profile["tools"]}
    result["tools"] = {name: path is not None for name, path in resolved_tools.items()}
    if operation == "probe" and profile.get("graphics", False):
        result["graphics"] = inspect_graphics(workspace, system, timeout)
    missing = [name for name, path in resolved_tools.items() if path is None]
    if missing or missing_paths:
        problems = []
        diagnostics = []
        if missing:
            problems.append("Tools missing from PATH: " + ", ".join(missing))
            diagnostics.append(dict(code="required_tools_missing", action="review_dependencies", operation=operation, count=len(missing)))
        if missing_paths:
            problems.append("Workspace files missing: " + ", ".join(missing_paths))
            diagnostics.append(dict(code="required_files_missing", action="restore_project_files", operation=operation, count=len(missing_paths)))
        return dict(result, status="dependency_missing", message="\n".join(problems), diagnostics=diagnostics)
    if operation == "probe":
        return dict(result, status="ok", capabilities=["cancel_on_stdin_eof"] if os.name == "posix" else [])
    if operation == "test" and not resolved_build_dir.is_dir():
        return failure(result, "precondition_failed", "build_required", "run_build", "Run build with the same profile first")

    deadline = time.monotonic() + timeout
    for index, arguments in enumerate(profile[operation], 1):
        if cancelled is not None and cancelled.is_set():
            return failure(result, "cancelled", "command_cancelled", "retry_operation", "Operation cancelled", step=index)
        argv = [arguments[0], *(arg.replace("{build_dir}", build_dir.as_posix()) for arg in arguments[1:])]
        command = [str(Path(resolved_tools[argv[0]]).absolute()), *argv[1:]]
        step = {"argv": argv, "exit_code": None, "stdout": "", "stderr": ""}
        result["steps"].append(step)
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            return failure(result, "timeout", "command_timeout", "review_timeout", "Operation exceeded its time limit", step=index)
        try:
            with tempfile.TemporaryFile() as stdout, tempfile.TemporaryFile() as stderr:
                try:
                    exit_code = run_command(command, workspace, stdout, stderr, remaining, cancelled)
                finally:
                    step["stdout"] = output_tail(stdout)
                    step["stderr"] = output_tail(stderr)
        except subprocess.TimeoutExpired:
            return failure(result, "timeout", "command_timeout", "review_timeout", "Operation exceeded its time limit", step=index)
        except CommandCancelled:
            return failure(result, "cancelled", "command_cancelled", "retry_operation", "Operation cancelled", step=index)
        except PermissionError as error:
            return failure(result, "permission_denied", "command_access_denied", "check_permissions", str(error), step=index)
        except OSError as error:
            return failure(result, "launch_failed", "command_launch_failed", "check_executable", str(error), step=index)

        step["exit_code"] = exit_code
        if exit_code:
            return failure(result, "command_failed", "command_nonzero", "review_step_log",
                           f"Command step {index} exited with code {exit_code}", step=index, exit_code=exit_code)

    return dict(result, status="ok", exit_code=0)


class JsonArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        result = new_result(platform.system(), None, None)
        print(json.dumps(failure(result, "invalid_request", "invalid_arguments", "check_arguments", message)))
        self.exit(2)


def main():
    parser = JsonArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=COMMANDS)
    parser.add_argument("--profile", help="required for probe, build, test and verify")
    parser.add_argument("--workspace", type=Path, default=Path.cwd())
    parser.add_argument("--timeout", type=int, default=300, help="timeout in seconds per operation (per stage for verify)")
    parser.add_argument("--cancel-on-stdin-eof", action="store_true", help="cancel on stdin data or EOF (POSIX build/test controllers only)")
    args = parser.parse_args()
    if args.timeout < 1:
        parser.error("--timeout must be a positive integer")
    if args.operation == "profiles" and args.profile is not None:
        parser.error("profiles does not accept --profile")
    if args.operation != "profiles" and not args.profile:
        parser.error(f"{args.operation} requires --profile")
    cancelled = None
    if args.cancel_on_stdin_eof:
        if os.name != "posix" or args.operation not in ("build", "test"):
            parser.error("--cancel-on-stdin-eof is supported for POSIX build and test")
        cancelled = threading.Event()

        def watch_input():
            # Read the pipe directly so interpreter shutdown never waits on a buffered-reader lock.
            try:
                os.read(sys.stdin.fileno(), 1)
            except OSError:
                pass
            finally:
                cancelled.set()

        threading.Thread(target=watch_input, daemon=True).start()
    result = perform(args.workspace, args.operation, args.profile, args.timeout, cancelled)
    print(json.dumps(result))
    return 0 if result["status"] == "ok" else 1


if __name__ == "__main__":
    raise SystemExit(main())
