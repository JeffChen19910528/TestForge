const http = require('node:http')
const page = `<!doctype html><title>Sign in</title>
<form><label>Name <input id="name"></label><button>Sign in</button></form><p id="greeting"></p>
<script>document.querySelector('form').onsubmit = (e) => { e.preventDefault(); greeting.textContent = 'Welcome, ' + document.getElementById('name').value }</script>`
http.createServer((req, res) => { res.setHeader('content-type', 'text/html'); res.end(page) }).listen(4599, '127.0.0.1')
