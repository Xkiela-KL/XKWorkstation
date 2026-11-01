import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).with_name("xkworkstation_mcp.py")
spec = importlib.util.spec_from_file_location("bridge", SCRIPT)
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


class TransportTests(unittest.TestCase):
    def test_protocol_handshake_and_notifications(self):
        messages = [
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18"}},
            {"jsonrpc": "2.0", "method": "notifications/initialized"},
            {"jsonrpc": "2.0", "id": 2, "method": "ping"},
            {"jsonrpc": "2.0", "id": 3, "method": "unsupported"},
        ]
        p = subprocess.run([sys.executable, str(SCRIPT)], input="\n".join(map(json.dumps, messages)) + "\n", capture_output=True, text=True, timeout=5)
        self.assertEqual(p.returncode, 0)
        replies = list(map(json.loads, p.stdout.splitlines()))
        self.assertEqual(len(replies), 3)
        self.assertEqual(replies[0]["result"]["protocolVersion"], "2025-06-18")
        self.assertEqual(replies[1]["result"], {})
        self.assertEqual(replies[2]["error"]["code"], -32601)
        self.assertEqual(p.stderr, "")

    def test_failure_never_leaks_credential_or_retries(self):
        with patch.object(bridge, "request", side_effect=OSError("secret-credential")) as request:
            result = bridge.dispatch({"method": "tools/call", "params": {"name": "workstation_power", "arguments": {"action": "lock", "requestId": "same-id"}}})
        self.assertTrue(result["isError"])
        self.assertNotIn("secret-credential", json.dumps(result))
        request.assert_called_once()

    def test_blocked_action_is_tool_error(self):
        with patch.object(bridge, "request", return_value={"ok": False, "message": "Build active"}):
            result = bridge.dispatch({"method": "tools/call", "params": {"name": "workstation_power"}})
        self.assertTrue(result["isError"])


if __name__ == "__main__":
    unittest.main()
