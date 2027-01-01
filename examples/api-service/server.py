"""A tiny REST service backed by SQLite, used to demonstrate API, integration and workflow tests."""
import json
import sqlite3
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

database = sqlite3.connect(":memory:", check_same_thread=False)
database.execute("create table items(id integer primary key, name text not null)")

PAGE = b"""<!doctype html><title>Items</title><h1>Items</h1>
<form><input id="name" aria-label="Item name"><button>Add</button></form><ul id="list"></ul>
<script>
const headers = {'content-type': 'application/json', authorization: 'Bearer demo-token'}
document.querySelector('form').onsubmit = async (e) => {
  e.preventDefault()
  const item = await (await fetch('/items', {method: 'POST', headers, body: JSON.stringify({name: document.getElementById('name').value})})).json()
  const li = document.createElement('li'); li.textContent = item.name; document.getElementById('list').append(li)
}
</script>"""


class Handler(BaseHTTPRequestHandler):
    def reply(self, status, body, kind="application/json"):
        data = body if isinstance(body, bytes) else json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def body(self):
        return json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}")

    def do_GET(self):
        if self.path == "/health":
            return self.reply(200, {"status": "ok"})
        if self.path == "/":
            return self.reply(200, PAGE, "text/html")
        if self.path.startswith("/items/"):
            row = database.execute("select id, name from items where id = ?", (self.path[7:],)).fetchone()
            return self.reply(200, {"id": row[0], "name": row[1]}) if row else self.reply(404, {"error": "not found"})
        self.reply(404, {"error": "not found"})

    def do_POST(self):
        if self.path == "/login":
            ok = self.body().get("user") == "demo"
            return self.reply(200, {"token": "demo-token"}) if ok else self.reply(401, {"error": "unknown user"})
        if self.path == "/items":
            if self.headers.get("Authorization") != "Bearer demo-token":
                return self.reply(401, {"error": "unauthorized"})
            name = self.body().get("name")
            if not name:
                return self.reply(400, {"error": "name is required"})
            cursor = database.execute("insert into items(name) values (?)", (name,))
            return self.reply(201, {"id": cursor.lastrowid, "name": name})
        self.reply(404, {"error": "not found"})


ThreadingHTTPServer(("127.0.0.1", int(sys.argv[1])), Handler).serve_forever()
