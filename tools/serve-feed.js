// Local stand-in for the R2 bucket: plain GETs over loopback, no auth.
// Usage: node serve-feed.js <feed folder> [port]
const http = require('http'), fs = require('fs'), path = require('path');
const root = path.resolve(process.argv[2]), port = Number(process.argv[3] || 8765);

http.createServer((req, res) => {
  const rel = decodeURIComponent(new URL(req.url, 'http://x').pathname).replace(/^\/+/, '');
  const file = path.resolve(root, rel);
  if (!file.startsWith(root + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) {
    res.writeHead(404);
    res.end();
    console.log('404', rel);
    return;
  }
  const size = fs.statSync(file).size;
  const range = /^bytes=(\d+)-$/.exec(req.headers.range || '');
  if (range && Number(range[1]) < size) {
    res.writeHead(206, { 'Content-Length': size - range[1], 'Content-Range': `bytes ${range[1]}-${size - 1}/${size}` });
    fs.createReadStream(file, { start: Number(range[1]) }).pipe(res);
    console.log('206', rel, range[1]);
    return;
  }
  res.writeHead(200, { 'Content-Length': size, 'Cache-Control': 'no-cache', 'Accept-Ranges': 'bytes' });
  fs.createReadStream(file).pipe(res);
  console.log('200', rel, size);
}).listen(port, '127.0.0.1', () => console.log(`Serving ${root} at http://127.0.0.1:${port}/manifest.json`));
