const http = require('http');
const fs = require('fs');
const path = require('path');
const root = process.cwd();
const types = { '.html':'text/html; charset=utf-8', '.png':'image/png', '.css':'text/css' };
http.createServer((req, res) => {
  let p = decodeURIComponent(req.url.split('?')[0]);
  if (p === '/') p = '/coin-rs232.html';
  const f = path.join(root, p);
  if (!f.startsWith(root)) { res.writeHead(403); res.end(); return; }
  fs.readFile(f, (e, b) => {
    if (e) { res.writeHead(404); res.end('not found'); return; }
    res.writeHead(200, { 'Content-Type': types[path.extname(f)] || 'application/octet-stream' });
    res.end(b);
  });
}).listen(8099, '127.0.0.1', () => console.log('ready'));