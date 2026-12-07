"""Serveur HTTP local simulant la configuration d'un établissement dans le test MSIX."""

import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/api/sante":
            self.respond(200, {"ok": True})
        elif self.path == "/api/installation":
            print("Configuration demandee", flush=True)
            self.respond(200, {"isConfigured": True, "schoolName": "SCOLIA MSIX Validation"})
        else:
            self.respond(404, {})

    def respond(self, status, value):
        body = json.dumps(value).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
    Path(sys.argv[1]).write_text(str(server.server_port), encoding="ascii")
    server.serve_forever()
