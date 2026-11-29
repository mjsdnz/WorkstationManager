"""Build or validate a declared shader using the tools already on PATH."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile

from workstation import workspace_path


TARGETS = ("vulkan1.1", "vulkan1.2", "vulkan1.3")
COMPILERS = {"glslc": "GLSL", "spirv-as": "SPIR-V assembly"}
REPORT = "shader-report.json"


def digest(path):
    with path.open("rb") as stream:
        checksum = hashlib.sha256()
        for data in iter(lambda: stream.read(65536), b""):
            checksum.update(data)
        return checksum.hexdigest()


def validate(target, artifact):
    subprocess.run(["spirv-val", "--target-env", target, str(artifact)], check=True)


def build(source, source_name, output, compiler, target):
    if not source.is_file():
        raise ValueError("Shader source is missing")
    source_hash = digest(source)
    version = subprocess.run([compiler, "--version"], check=True, capture_output=True,
                             encoding="utf-8", errors="replace").stdout.strip()[:1000]
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".shader-", dir=output) as scratch:
        temporary = Path(scratch)
        compiled = temporary / "candidate.spv"
        target_args = [f"--target-env={target}"] if compiler == "glslc" else ["--target-env", target]
        subprocess.run([compiler, *target_args, str(source), "-o", str(compiled)], check=True)
        validate(target, compiled)
        if digest(source) != source_hash:
            raise ValueError("Shader source changed during compilation")
        artifact_hash = digest(compiled)
        artifact = f"shader-{artifact_hash}.spv"
        report = {
            "version": 1, "source": source_name, "source_sha256": source_hash,
            "input_format": COMPILERS[compiler], "compiler": compiler, "compiler_version": version,
            "target_env": target, "artifact": artifact, "artifact_sha256": artifact_hash,
            "validation": "passed",
        }
        report_tmp = temporary / REPORT
        report_tmp.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        # Publish a reference only after both compilation and validation have succeeded.
        compiled.replace(output / artifact)
        report_tmp.replace(output / REPORT)
    return report


def verify(source, source_name, output, compiler, target):
    report = json.loads(workspace_path(output, REPORT).read_text(encoding="utf-8"))
    if (not isinstance(report, dict) or report.get("version") != 1 or report.get("source") != source_name
            or report.get("source_sha256") != digest(source) or report.get("target_env") != target
            or report.get("compiler") != compiler or report.get("validation") != "passed"):
        raise ValueError("Shader report does not match the source or target. Rebuild this profile.")
    artifact_hash = report.get("artifact_sha256")
    if (not isinstance(artifact_hash, str) or not re.fullmatch(r"[a-f0-9]{64}", artifact_hash)
            or report.get("artifact") != f"shader-{artifact_hash}.spv"):
        raise ValueError("Invalid shader artifact reference. Rebuild this profile.")
    artifact = workspace_path(output, report["artifact"])
    if digest(artifact) != artifact_hash:
        raise ValueError("Shader artifact checksum does not match. Rebuild this profile.")
    validate(target, artifact)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation", choices=("build", "test"))
    parser.add_argument("--source", required=True)
    parser.add_argument("--build-dir", required=True)
    parser.add_argument("--compiler", choices=COMPILERS, required=True)
    parser.add_argument("--target-env", choices=TARGETS, required=True)
    args = parser.parse_args()
    root = Path.cwd().resolve()
    try:
        source = workspace_path(root, args.source)
        output = workspace_path(root, args.build_dir)
        operation = build if args.operation == "build" else verify
        report = operation(source, source.relative_to(root).as_posix(), output, args.compiler, args.target_env)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Shader task failed: {error}\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()
