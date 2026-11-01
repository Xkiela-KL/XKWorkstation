#!/usr/bin/env python3
"""Read-only end-to-end acceptance probe. Prints counts/flags, never transcript text, tokens or raw errors.

Run on the Pi after deployment. Invokes the installed stdio MCP transport, its private socket,
the authenticated dashboard client and Windows orchestrator. No agent, editor or mutation call.
"""
import json
from pathlib import Path
import subprocess
import sys

STATE = {"step": "setup"}


def main():
    process = subprocess.Popen([sys.executable, str(Path(__file__).with_name("xkworkstation_mcp.py"))],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    sequence = 0

    def rpc(method, params):
        nonlocal sequence
        STATE["step"] = method + (":" + params["name"] if "name" in params else "")
        sequence += 1
        process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": sequence, "method": method, "params": params}) + "\n")
        process.stdin.flush()
        reply = json.loads(process.stdout.readline())
        if "error" in reply:
            raise RuntimeError("MCP request rejected")
        return reply["result"]

    def call(name, arguments):
        result = rpc("tools/call", {"name": name, "arguments": arguments})
        payload = json.loads(result["content"][0]["text"])
        if result.get("isError") or not payload.get("ok"):
            raise RuntimeError("Read tool unavailable")
        return payload["data"]

    try:
        rpc("initialize", {"protocolVersion": "2025-06-18", "clientInfo": {"name": "xk-thread-read-probe", "version": "1.0"}})
        tools = {t["name"] for t in rpc("tools/list", {})["tools"]}
        required = {"project_threads", "project_thread_read", "project_job_read", "project_plan_submit", "editor_start"}
        assert required <= tools, "Missing tool definitions"
        project = next(p for p in call("projects_list", {})["projects"] if p["id"] == "police-game")
        page = call("project_threads", {"projectId": "police-game", "offset": 0, "limit": 100})
        # A cold, bounded inventory scan can return an explicit partial page. Only reads are repeated.
        for _ in range(2):
            if not page["scanTruncated"]:
                break
            page = call("project_threads", {"projectId": "police-game", "offset": 0, "limit": 100})
        providers = {}
        samples = []
        for row in page["threads"]:
            providers[row["provider"]] = providers.get(row["provider"], 0) + 1
        for provider in ("claude-code", "codex"):
            row = next(t for t in page["threads"] if t["provider"] == provider)
            detail = call("project_thread_read", {"projectId": "police-game", "threadId": row["id"], "offset": 0, "limit": 2})
            assert detail["historyState"].startswith("Historical"), "History incorrectly marked live"
            assert detail["messages"], "No transcript messages"
            samples.append({"provider": provider, "messageCount": detail["messageCount"], "pageMessages": len(detail["messages"]),
                            "hasRecordedResult": bool(detail.get("result")), "hasReadTimestamp": bool(detail.get("readUtc"))})
        # Invalid reads must fail; never invoke mutation tools even with fabricated IDs.
        foreign = rpc("tools/call", {"name": "project_thread_read", "arguments": {
            "projectId": "zombie-game", "threadId": page["threads"][0]["id"], "offset": 0, "limit": 1}})
        assert foreign.get("isError"), "Cross-project read accepted"
        invalid = rpc("tools/call", {"name": "project_threads", "arguments": {
            "projectId": "police-game", "offset": -1, "limit": 10}})
        assert invalid.get("isError"), "Invalid page accepted"
        print(json.dumps({"ok": True, "newTools": sorted(required), "providers": providers, "samples": samples,
                          "scanTruncated": page["scanTruncated"], "unavailableSources": page["unavailableSources"],
                          "nextOffset": page.get("nextOffset"), "planProviders": project["capabilities"].get("planProviders", []),
                          "crossProjectRejected": True, "invalidReadRejected": True, "mutationsInvoked": 0}))
    finally:
        process.stdin.close()
        try:
            process.wait(timeout=3)
        except subprocess.TimeoutExpired:
            process.kill()  # only this probe's own stdio transport
            process.wait()


if __name__ == "__main__":
    try:
        main()
    except (AssertionError, OSError, ValueError, KeyError, StopIteration, RuntimeError) as error:
        print(json.dumps({"ok": False, "step": STATE["step"], "errorType": type(error).__name__,
                          "error": "Thread acceptance probe failed; no transcript or credentials printed"}))
        sys.exit(1)
