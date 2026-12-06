#!/usr/bin/env node
// Burpの上流プロキシとして動き、許可した宛先（--allow）への要求だけを中継し、それ以外を403で拒否する。
// Burpが実際に送った要求を記録し、診断の規模と、対象以外へ送っていないことを後で確かめるための補助ツール。
// 記録はメソッド・パス・状態・応答時間・サイズだけで、ヘッダーと本文（認証情報を含み得る）は残さない。
// HTTPSの宛先はCONNECTのトンネルとして中継するため、記録できるのは宛先とバイト数だけになる。
'use strict';
const http = require('http');
const net = require('net');
const fs = require('fs');

const USAGE = `使い方:
  node burp-scope-proxy.cjs --allow <http(s)://ホスト:ポート> [--allow ...] [--port 18492] [--log 送信記録.jsonl]

BurpのSettings → Network → Connections → Upstream proxy servers で、宛先 * を 127.0.0.1:<port> へ送るルールを追加して使います。
`;

function parseArgs(argv) {
  const opts = { port: 18492, allow: [] };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    const v = argv[i + 1];
    if (a === '--port') { opts.port = Number(v); i++; }
    else if (a === '--allow') { opts.allow.push(parseAllow(v)); i++; }
    else if (a === '--log') { opts.log = v; i++; }
    else if (a === '-h' || a === '--help') opts.help = true;
    else throw new Error(`不明なオプション: ${a}`);
  }
  if (!opts.help && !opts.allow.length) throw new Error('--allow で許可する宛先を1つ以上指定してください');
  return opts;
}

function parseAllow(text) {
  if (!text) throw new Error('--allow に値がありません');
  const u = new URL(text);
  if (!['http:', 'https:'].includes(u.protocol)) throw new Error(`--allow は http(s)://ホスト:ポート の形で指定してください: ${text}`);
  return { protocol: u.protocol, host: u.hostname.toLowerCase(), port: u.port || (u.protocol === 'https:' ? '443' : '80') };
}

function isAllowedUrl(allow, url) {
  return allow.some(a => a.protocol === url.protocol && a.host === url.hostname.toLowerCase() && a.port === (url.port || (url.protocol === 'https:' ? '443' : '80')));
}

function isAllowedConnect(allow, authority) {
  const m = /^\[?([^\]]+?)\]?:(\d+)$/.exec(authority || '');
  if (!m) return false;
  return allow.some(a => a.protocol === 'https:' && a.host === m[1].toLowerCase() && a.port === m[2]);
}

function createProxy(opts) {
  const log = opts.log ? fs.createWriteStream(opts.log, { flags: 'a' }) : null;
  const agent = new http.Agent({ keepAlive: true, maxSockets: 32 });
  let seq = 0;
  const record = entry => { const row = { seq: ++seq, at: new Date().toISOString(), ...entry }; if (log) log.write(JSON.stringify(row) + '\n'); if (opts.onRecord) opts.onRecord(row); };

  const server = http.createServer((req, res) => {
    req.on('error', () => {}); res.on('error', () => {});
    let target = null;
    try { target = new URL(req.url); } catch { /* origin-form: not a proxy request */ }
    if (!target || target.protocol !== 'http:' || !isAllowedUrl(opts.allow, target)) {
      record({ method: req.method, url: String(req.url).split('?')[0].slice(0, 200), blocked: true });
      res.writeHead(403, { 'content-type': 'text/plain' }); res.end('blocked by scope proxy'); req.resume(); return;
    }
    const started = Date.now();
    let sent = 0;
    req.on('data', c => { sent += c.length; });
    const headers = { ...req.headers };
    delete headers['proxy-connection'];
    const up = http.request({ host: target.hostname, port: Number(target.port || 80), method: req.method, path: target.pathname + target.search, headers, agent }, upRes => {
      let received = 0;
      upRes.on('data', c => { received += c.length; });
      upRes.on('end', () => record({ method: req.method, origin: target.origin, path: target.pathname, query: target.search.length > 0, status: upRes.statusCode, ms: Date.now() - started, requestBytes: sent, responseBytes: received }));
      res.writeHead(upRes.statusCode, upRes.headers);
      upRes.pipe(res);
    });
    up.setTimeout(60000, () => up.destroy(new Error('timeout')));
    up.on('error', err => {
      record({ method: req.method, origin: target.origin, path: target.pathname, error: err.message, ms: Date.now() - started });
      if (!res.headersSent) res.writeHead(502, { 'content-type': 'text/plain' });
      res.end('upstream error');
    });
    req.pipe(up);
  });

  server.on('connect', (req, socket, head) => {
    socket.on('error', () => {});
    if (!isAllowedConnect(opts.allow, req.url)) {
      record({ method: 'CONNECT', url: String(req.url).slice(0, 200), blocked: true });
      socket.end('HTTP/1.1 403 Forbidden\r\n\r\n'); return;
    }
    const [host, port] = [req.url.replace(/:\d+$/, '').replace(/^\[|\]$/g, ''), Number(req.url.split(':').pop())];
    const started = Date.now();
    let up = 0, down = 0;
    const upstream = net.connect(port, host, () => {
      socket.write('HTTP/1.1 200 Connection Established\r\n\r\n');
      if (head && head.length) upstream.write(head);
      socket.pipe(upstream); upstream.pipe(socket);
    });
    socket.on('data', c => { up += c.length; });
    upstream.on('data', c => { down += c.length; });
    let done = false;
    const close = error => { if (done) return; done = true; record({ method: 'CONNECT', url: req.url, ms: Date.now() - started, requestBytes: up, responseBytes: down, error }); socket.destroy(); upstream.destroy(); };
    upstream.on('error', e => close(e.message));
    upstream.on('close', () => close());
    socket.on('close', () => close());
  });
  server.on('clientError', (err, socket) => socket.destroy());
  server.on('close', () => { agent.destroy(); if (log) log.end(); });
  return server;
}

if (require.main === module) {
  let opts;
  try { opts = parseArgs(process.argv.slice(2)); } catch (e) { console.error(e.message); console.error(USAGE); process.exit(2); }
  if (opts.help) { console.log(USAGE); process.exit(0); }
  const server = createProxy(opts);
  server.listen(opts.port, '127.0.0.1', () => console.log(`scope proxy listening on 127.0.0.1:${opts.port} -> ${opts.allow.map(a => `${a.protocol}//${a.host}:${a.port}`).join(', ')}`));
}

module.exports = { parseArgs, parseAllow, isAllowedUrl, isAllowedConnect, createProxy };
