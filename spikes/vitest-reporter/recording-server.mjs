// A stand-in console for the spike: answers /api/ping and appends every event POSTed to
// /api/ingest to a JSONL file, so the wire can be read exactly. Usage: node recording-server.mjs [port] [file]
import { appendFileSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';

const port = Number(process.argv[2] ?? 5599);
const file = process.argv[3] ?? 'events.jsonl';
writeFileSync(file, '');

createServer((req, res) => {
  if (req.method === 'GET' && req.url === '/api/ping') {
    res.writeHead(200, { 'content-type': 'application/json' }).end('{"tool":"recorder","version":"0.0.0"}');
    return;
  }
  if (req.method === 'POST' && req.url === '/api/ingest') {
    let body = '';
    req.on('data', (c) => (body += c));
    req.on('end', () => {
      const { events } = JSON.parse(body);
      for (const e of events) appendFileSync(file, JSON.stringify(e) + '\n');
      res.writeHead(202).end();
    });
    return;
  }
  res.writeHead(404).end();
}).listen(port, () => console.log(`recording on ${port} into ${file}`));
