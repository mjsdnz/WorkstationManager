"""Expose the workstation operations to a local MCP client over stdio."""

import argparse
import json
from pathlib import Path
import re
import sys

from workstation import OPERATIONS, load_profile, perform


PROTOCOL_VERSIONS = ("2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05")
DESCRIPTIONS = {
    "probe": "Check required tools and files for the selected profile.",
    "build": "Build the configured project with a selected profile.",
    "test": "Run tests against the selected profile's existing build.",
    "verify": "Check, build and test the selected profile, stopping at the first failed stage.",
}


class RpcError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def tool_catalog(profiles, operations):
    return [
        {
            "name": name,
            "description": DESCRIPTIONS[name],
            "inputSchema": {
                "type": "object",
                "properties": {"profile": {"type": "string", "enum": profiles}},
                "required": ["profile"],
                "additionalProperties": False,
            },
            "annotations": {"readOnlyHint": name == "probe"},
        }
        for name in operations
    ]


def summarize(result):
    # The CLI retains diagnostics locally. MCP returns only structured status.
    names = {key: value for key, value in result["tools"].items() if re.fullmatch(r"[\w.+-]+", key)}
    summary = {
        key: result[key] for key in ("version", "operation", "profile", "system", "status", "exit_code", "build_dir")
    } | {"tools": names, "steps": [{"exit_code": step["exit_code"]} for step in result["steps"]]}
    summary["diagnostics"] = result.get("diagnostics", [])
    if "stages" in result:
        summary["stages"] = [summarize(stage) for stage in result["stages"]]
        summary["skipped"] = result["skipped"]
    if "graphics" in result:
        summary["graphics"] = result["graphics"]
    return summary


class WorkstationServer:
    def __init__(self, workspace, profiles, operations, timeout):
        self.workspace = workspace
        self.profiles = profiles
        self.operations = operations
        self.timeout = timeout
        self.protocol = None
        self.ready = False

    def dispatch(self, method, params):
        if method == "initialize":
            if self.protocol is not None:
                raise RpcError(-32600, "Session already initialized")
            version = params.get("protocolVersion")
            if not isinstance(version, str):
                raise RpcError(-32602, "Expected a protocol version string")
            self.protocol = version if version in PROTOCOL_VERSIONS else PROTOCOL_VERSIONS[0]
            return {
                "protocolVersion": self.protocol,
                "capabilities": {"tools": {}},
                "serverInfo": {"name": "project-workstation", "version": "1.0.0"},
            }
        if method == "ping":
            return {}
        if not self.ready:
            raise RpcError(-32002, "Session is not initialized")
        if method == "tools/list":
            if params.get("cursor") is not None:
                raise RpcError(-32602, "Unknown cursor")
            return {"tools": tool_catalog(self.profiles, self.operations)}
        if method == "tools/call":
            name = params.get("name")
            if name not in self.operations:
                raise RpcError(-32602, "Unknown tool")
            args = params.get("arguments")
            if not isinstance(args, dict) or args.keys() != {"profile"} or args["profile"] not in self.profiles:
                raise RpcError(-32602, "Expected one configured profile")
            result = summarize(perform(self.workspace, name, args["profile"], self.timeout))
            reply = {
                "content": [{"type": "text", "text": json.dumps(result)}],
                "isError": result["status"] != "ok",
            }
            if self.protocol in PROTOCOL_VERSIONS[:2]:
                reply["structuredContent"] = result
            return reply
        raise RpcError(-32601, "Method not found")

    def handle(self, raw):
        request_id = None
        envelope = {"jsonrpc": "2.0"}
        try:
            try:
                request = json.loads(raw.decode("utf-8"))
            except (UnicodeDecodeError, ValueError) as error:
                raise RpcError(-32700, "Invalid JSON") from error
            if not isinstance(request, dict) or request.get("jsonrpc") != "2.0":
                raise RpcError(-32600, "Invalid request")
            method = request.get("method")
            if not isinstance(method, str):
                raise RpcError(-32600, "Expected a method name")
            if "id" not in request:
                if method == "notifications/initialized" and self.protocol is not None:
                    self.ready = True
                return None
            request_id = request["id"]
            if type(request_id) not in (int, str):
                request_id = None
                raise RpcError(-32600, "Invalid request ID")
            params = request.get("params", {})
            if not isinstance(params, dict):
                raise RpcError(-32602, "Expected named parameters")
            return dict(envelope, id=request_id, result=self.dispatch(method, params))
        except RpcError as error:
            return dict(envelope, id=request_id, error={"code": error.code, "message": str(error)})
        except (OSError, RuntimeError):
            return dict(envelope, id=request_id, error={"code": -32603, "message": "Workstation unavailable"})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--workspace", type=Path, required=True)
    parser.add_argument("--profile", action="append", required=True)
    parser.add_argument("--timeout", type=int, default=300)
    parser.add_argument("--probe-only", action="store_true")
    parser.add_argument("--enable-verify", action="store_true", help="expose the combined verify tool for trusted projects")
    args = parser.parse_args()
    if args.timeout < 1:
        parser.error("--timeout must be a positive integer")
    try:
        workspace = args.workspace.resolve(strict=True)
        profiles = list(dict.fromkeys(args.profile))
        for name in profiles:
            load_profile(workspace, name)
    except (OSError, RuntimeError, ValueError):
        parser.error("Could not load the configured workspace profiles. Run the CLI probe for details.")

    operations = ("probe",) if args.probe_only else OPERATIONS
    if args.enable_verify and not args.probe_only:
        operations += ("verify",)
    server = WorkstationServer(workspace, profiles, operations, args.timeout)
    for line in sys.stdin.buffer:
        response = server.handle(line)
        if response is not None:
            print(json.dumps(response), flush=True)


if __name__ == "__main__":
    main()
