#!/usr/bin/env python3
"""Read only thread metadata through Codex's supported app-server protocol.

An isolated reader does NOT know another process's live thread state. notLoaded
is therefore displayed as 'history; live state unknown', never idle/completed.
"""
import json
import os
from pathlib import Path
import select
import subprocess
import time


def observe():
    executable = Path.home() / ".local/bin/codex"
    process = subprocess.Popen([str(executable), "app-server", "--stdio"], stdin=subprocess.PIPE,
                               stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    buffer = b""
    deadline = time.monotonic() + 18

    def call(request_id, method, params):
        nonlocal buffer
        process.stdin.write((json.dumps({"id": request_id, "method": method, "params": params}) + "\n").encode())
        process.stdin.flush()
        while time.monotonic() < deadline:
            while b"\n" in buffer:
                line, buffer = buffer.split(b"\n", 1)
                response = json.loads(line)
                if response.get("id") == request_id:
                    if "error" in response:
                        raise ValueError("Unsupported metadata request")
                    return response["result"]
            if select.select([process.stdout], [], [], max(0, deadline - time.monotonic()))[0]:
                chunk = os.read(process.stdout.fileno(), 65536)
                if not chunk:
                    raise ConnectionError("Metadata reader disconnected")
                buffer += chunk
                if len(buffer) > 16 * 1024 * 1024:
                    raise ValueError("Metadata response exceeds limit")
        raise TimeoutError()

    try:
        call(1, "initialize", {"clientInfo": {"name": "xkworkstation_metadata", "version": "1.0.0"}})
        process.stdin.write(b'{"method":"initialized","params":{}}\n')
        process.stdin.flush()
        cursor = None
        threads = []
        for page in range(20):
            result = call(page + 2, "thread/list", {"limit": 100, "cursor": cursor, "sortKey": "updated_at",
                "useStateDbOnly": True, "sourceKinds": ["cli", "vscode", "exec", "appServer", "subAgent", "subAgentReview", "subAgentCompact", "subAgentThreadSpawn", "subAgentOther", "unknown"]})
            for thread in result["data"]:
                threads.append({"id": thread["id"], "name": thread.get("name") or "Codex " + thread["id"][:8],
                    "cwd": thread.get("cwd") or "", "updatedAt": thread.get("updatedAt"), "state": "HistoryOnly"})
            cursor = result.get("nextCursor")
            if not cursor:
                break
        return {"ok": True, "truncated": bool(cursor), "threads": threads}
    finally:
        process.stdin.close()
        try:
            process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            process.terminate()
            try:
                process.wait(timeout=2)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=2)


if __name__ == "__main__":
    try:
        print(json.dumps(observe(), ensure_ascii=False))
    except Exception:
        print(json.dumps({"ok": False, "truncated": False, "threads": [], "error": "Codex-Metadaten nicht erreichbar"}))
