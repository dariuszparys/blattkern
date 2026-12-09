"""Run an already-built package consumer without outbound network access."""
from __future__ import annotations

import os
from pathlib import Path
import subprocess
import sys


def run_offline(executable: Path, args: list[str | Path], cwd: Path) -> str:
    executable = executable.resolve(strict=True)
    if sys.platform == "linux":
        # Enter the new network namespace as root, then return to the caller's
        # UID and GID before starting the consumer. sudo may discard apphost paths.
        command = [] if os.geteuid() == 0 else ["sudo", "-n", "--"]
        command += ["unshare", "--net", "--setgid", str(os.getgid()), "--setuid", str(os.getuid()),
                    "--", "/usr/bin/env"]
        command.extend(f"{name}={value}" for name, value in os.environ.items() if name.startswith("DOTNET_ROOT"))
    elif sys.platform == "darwin":
        command = ["/usr/bin/sandbox-exec", "-p", "(version 1)(allow default)(deny network*)"]
    elif sys.platform == "win32":
        command = ["pwsh", "-NoProfile", "-NonInteractive", "-File",
                   Path(__file__).with_name("offline-consumer.ps1").resolve()]
    else:
        raise ValueError(f"No offline consumer runner for {sys.platform}")
    return subprocess.check_output([*command, executable, *args], cwd=cwd, encoding="utf-8")
