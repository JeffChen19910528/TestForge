"""A shop service that depends on a pricing API and a database, both supplied by TestForge during tests."""
import json
import os
import sqlite3
import sys
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PRICING = os.environ["PRICING_URL"]
INVENTORY = os.environ["INVENTORY_URL"]
DATABASE = os.environ["DATABASE_PATH"]
ATTEMPTS = 3


def fetch(url):
    """Returns (status, body). Retries server errors; other failures are reported to the caller."""
    for attempt in range(1, ATTEMPTS + 1):
        try:
            with urllib.request.urlopen(url, timeout=4) as response:
                return 200, json.load(response)
        except urllib.error.HTTPError as error:
            if error.code < 500 or attempt == ATTEMPTS:
                return 502, {"error": "dependency failed", "upstream": error.code}
        except TimeoutError:
            return 504, {"error": "dependency timed out"}
        except urllib.error.URLError as error:
            if isinstance(error.reason, TimeoutError):
                return 504, {"error": "dependency timed out"}
            return 503, {"error": "dependency unavailable"}
        except (ConnectionError, OSError):
            return 502, {"error": "connection lost"}


class Handler(BaseHTTPRequestHandler):
    def reply(self, status, body):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path == "/health":
            return self.reply(200, {"status": "ok"})
        if self.path.startswith("/quote/"):
            return self.reply(*fetch(PRICING + "/price/" + self.path[7:]))
        if self.path == "/stock":
            return self.reply(*fetch(INVENTORY + "/stock"))
        self.reply(404, {"error": "not found"})

    def do_POST(self):
        if self.path != "/orders":
            return self.reply(404, {"error": "not found"})
        item = json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}")
        connection = sqlite3.connect(DATABASE)
        try:
            with connection:
                cursor = connection.execute("insert into orders(sku) values (?)", (item["sku"],))
            self.reply(201, {"id": cursor.lastrowid})
        finally:
            connection.close()


ThreadingHTTPServer(("127.0.0.1", int(sys.argv[1])), Handler).serve_forever()
