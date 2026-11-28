"""Append the manager's local WSL server to a user's Codex TOML configuration."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import tomllib


SERVER = "project_workstation_wsl"


def register(path, distro, project, profiles, preview=False):
    args = ["-d", distro, "--cd", project, "--exec", "python3", "-B",
            project.rstrip("/") + "/tools/workstation_mcp.py", "--workspace", project]
    for profile in profiles:
        args.extend(["--profile", profile])
    entry = {"command": "wsl.exe", "args": args, "tool_timeout_sec": 330,
             "default_tools_approval_mode": "writes"}

    if not preview:
        path.parent.mkdir(parents=True, exist_ok=True)
    try:
        handle = path.open("rb" if preview else "r+b")
    except FileNotFoundError:
        if preview:
            return "needs_registration"
        try:
            handle = path.open("x+b")
        except FileExistsError:
            handle = path.open("r+b")
    with handle:
        before = handle.read()
        config = tomllib.loads(before.decode("utf-8-sig"))
        servers = config.get("mcp_servers", {})
        scoped = hashlib.sha256(f"{distro.casefold()}\0{project}".encode("utf-8")).hexdigest()[:12]
        for name in (SERVER, f"{SERVER}_{scoped}"):
            existing = servers.get(name)
            if existing is None:
                break
            existing_args = existing.get("args", [])
            if not isinstance(existing_args, list):
                return "registration_conflict"
            normalized_args = ["python3" if arg == "python" and i > 0 and existing_args[i - 1] == "--exec" else arg
                               for i, arg in enumerate(existing_args)]
            if normalized_args[:9] == args[:9]:
                if existing.get("command", "").lower() == "wsl.exe" and normalized_args == args and existing.get("enabled", True):
                    return "already_registered"
                return "registration_conflict"
        else:
            return "registration_conflict"
        newline = "\r\n" if b"\r\n" in before else "\n"
        lines = [f"[mcp_servers.{name}]"]
        lines.extend(f"{key} = {json.dumps(value, ensure_ascii=False)}" for key, value in entry.items())
        tail = ((newline * 2 if before else "") + newline.join(lines) + newline).encode("utf-8")
        expected = dict(config, mcp_servers=dict(servers, **{name: entry}))
        if tomllib.loads((before + tail).decode("utf-8-sig")) != expected:
            raise ValueError("Registration would alter an existing setting")
        if preview:
            return "needs_registration"
        handle.write(tail)
        handle.flush()
        os.fsync(handle.fileno())
    return "registered"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Check registration without changing any files")
    parser.add_argument("config", type=Path)
    parser.add_argument("distro")
    parser.add_argument("project")
    parser.add_argument("profiles", nargs="+")
    args = parser.parse_args()
    if not args.project.startswith("/") or any(not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,47}", p) for p in args.profiles):
        parser.error("Expected an absolute Linux project path and valid profile names")
    try:
        print(register(args.config, args.distro, args.project, args.profiles, args.check))
    except (OSError, ValueError) as error:
        parser.exit(1, f"Could not update Codex configuration: {type(error).__name__}\n")


if __name__ == "__main__":
    main()
