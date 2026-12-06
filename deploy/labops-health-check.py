#!/usr/bin/python3
"""Forced SSH entry point for the LabOps container health checks."""

import json
import os
import socket
import subprocess
import sys
import uuid


def service_status():
    return subprocess.run(
        ["/usr/bin/systemctl", "is-active", "--quiet", "homelab-ops.service"],
        timeout=5,
        check=False,
    ).returncode == 0


def web_listener():
    with socket.create_connection(("10.0.10.12", 8080), timeout=5):
        return True


def disk_space():
    disk = os.statvfs("/")
    return disk.f_blocks > 0 and disk.f_bavail * 100 >= disk.f_blocks * 10


def main():
    if os.environ.get("SSH_ORIGINAL_COMMAND"):
        return 2
    try:
        line = sys.stdin.buffer.readline(8193)
        if len(line) > 8192 or not line.endswith(b"\n") or sys.stdin.buffer.read(1):
            return 2
        request = json.loads(line)
        if not isinstance(request, dict) or set(request) != {"requestId", "incidentId", "action", "arguments"}:
            return 2
        for field in ("requestId", "incidentId"):
            if not isinstance(request[field], str) or uuid.UUID(request[field]).int == 0:
                return 2
        if request["arguments"] != [] or not isinstance(request["action"], str):
            return 2

        checks = {
            "service-status": service_status,
            "web-listener-check": web_listener,
            "disk-space-check": disk_space,
        }
        check = checks.get(request["action"])
        if check is None:
            return 2
        return 0 if check() else 1
    except (ValueError, OSError, subprocess.SubprocessError):
        return 1


if __name__ == "__main__":
    sys.exit(main())
