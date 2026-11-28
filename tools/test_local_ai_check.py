import importlib.util
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import BytesIO
import json
from pathlib import Path
import unittest
from threading import Thread
from unittest.mock import patch


spec = importlib.util.spec_from_file_location("local_ai_check", Path(__file__).resolve().parents[1] / "windows/local_ai_check.py")
local_ai = importlib.util.module_from_spec(spec)
spec.loader.exec_module(local_ai)


class LocalAiCheckTest(unittest.TestCase):
    def test_only_loaded_local_model_is_smoke_tested(self):
        calls = []

        def send(path, body=None):
            calls.append((path, body))
            if path == "/api/ps":
                models = [{"name": "a:cloud", "digest": "x", "size": 100},
                          {"name": "local", "digest": "y", "size": 500, "size_vram": 400, "context_length": 2048}]
                return BytesIO(json.dumps({"models": models}).encode())
            return BytesIO(b'{"response":"{\\"status\\":"}\n{"response":"\\"ready\\"}","done":true}\n')

        result = local_ai.check_model(send)
        self.assertEqual((result["status"], result["name"], result["size_vram"]), ("ok", "local", 400))
        self.assertIn("first_output_ms", result)
        self.assertEqual(calls[1][1]["model"], "local")
        self.assertNotIn("context", calls[1][1])

    def test_no_loaded_model_does_not_trigger_generation(self):
        def send(path, body=None):
            self.assertEqual(path, "/api/ps")
            return BytesIO(b'{"models": []}')

        self.assertEqual(local_ai.check_model(send)["status"], "no_local_model_loaded")

    def test_unavailable_service_is_reported(self):
        def send(path, body=None):
            raise ConnectionRefusedError()

        self.assertEqual(local_ai.check_model(send)["status"], "service_unavailable")

    def test_loopback_transport_uses_stream_and_declines_redirects(self):
        calls = []

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format, *args):
                pass

            def do_GET(self):
                calls.append(self.path)
                payload = {"models": [{"name": "fixture", "digest": "fixture-hash", "size": 42}]}
                self.send_response(200)
                self.end_headers()
                self.wfile.write(json.dumps(payload).encode())

            def do_POST(self):
                request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                calls.append((self.path, request))
                if self.path == "/redirect":
                    self.send_response(307)
                    self.send_header("Location", self.server_url + "/unexpected")
                    self.end_headers()
                    return
                self.send_response(200)
                self.end_headers()
                for event in ({"response": '{"status":'}, {"response": '"ready"}', "done": True}):
                    self.wfile.write(json.dumps(event).encode() + b"\n")

        with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            Handler.server_url = f"http://127.0.0.1:{server.server_port}"
            worker = Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                with patch.object(local_ai, "LOCAL_OLLAMA_URL", Handler.server_url):
                    self.assertEqual(local_ai.check_model()["status"], "ok")
                    with self.assertRaises(local_ai.URLError):
                        local_ai.request("/redirect", {"model": "fixture"})
            finally:
                server.shutdown()
                worker.join(timeout=2)
        self.assertEqual([call if isinstance(call, str) else call[0] for call in calls],
                         ["/api/ps", "/api/generate", "/redirect"])
        self.assertTrue(calls[1][1]["stream"])
