#!/usr/bin/env node
// ScopePilotが出力した requests/*.http を、利用者が指定した置換値で補完し、BurpのProxy経由で送る補助ツール。
// 送った要求はBurpのProxy > HTTP historyに残るため、そこから選んで能動スキャンできる。
// 対象固有の値は持たない。置換値（<NAME> の形）は --values / --set / --set-env / --capture で利用者が与える。
// 秘密の値（パスワードなど）は --set-env で環境変数から読み、記録やコンソールには値を出さない。
'use strict';
const fs = require('fs');
const path = require('path');
const http = require('http');
const https = require('https');
const tls = require('tls');

const PLACEHOLDER = /<([A-Z][A-Z0-9_]*)>/g;

const USAGE = `使い方:
  node burp-send-requests.cjs --requests <出力フォルダーまたはrequestsフォルダー> --origin <https://対象ホスト[:ポート]> [オプション]

オプション:
  --proxy <URL>             BurpのProxy（既定 http://127.0.0.1:8080）
  --values <file.json>      置換値のJSON（{"VIN":"..."} または {"<VIN>":"..."}）
  --set NAME=値             置換値を1つ指定（秘密でない値に使う）
  --set-env NAME=環境変数名  置換値を環境変数から読む（パスワードなど）
  --capture NAME=番号:場所   指定した番号の応答から値を取り出し、後の要求の置換値にする
                            場所は JSONのパス（例 token、data.access_token、items.0.id）
                            または header:ヘッダー名
  --only 0001,0005          送る番号を限定する（既定は全件）
  --delay-ms <ミリ秒>        要求の間隔（既定 300）
  --timeout-ms <ミリ秒>      1件の待ち時間（既定 60000）
  --log <file.jsonl>        送信記録（番号・メソッド・パス・状態・サイズだけ。値は残さない）
  --ca <Burpの証明書>        HTTPSの対象で、BurpのCA証明書（PEMまたはDER）を信頼する
  --insecure-tls            HTTPSの対象で、Burpの証明書を検証しない（--caを使えないとき）
  --allow-host-mismatch     .httpのHostと--originが違っても送る（既定は止める）
  --dry-run                 送らずに、送る順番と足りない置換値だけを表示する
`;

function parseArgs(argv) {
  const opts = { proxy: 'http://127.0.0.1:8080', values: {}, sets: [], envs: [], captures: [], only: null, delayMs: 300, timeoutMs: 60000 };
  const take = (i) => { if (i + 1 >= argv.length) throw new Error(`${argv[i]} に値がありません`); return argv[i + 1]; };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    switch (a) {
      case '--requests': opts.requests = take(i); i++; break;
      case '--origin': opts.origin = take(i); i++; break;
      case '--proxy': opts.proxy = take(i); i++; break;
      case '--values': opts.valuesFile = take(i); i++; break;
      case '--set': opts.sets.push(splitPair(take(i), a)); i++; break;
      case '--set-env': opts.envs.push(splitPair(take(i), a)); i++; break;
      case '--capture': opts.captures.push(parseCapture(take(i))); i++; break;
      case '--only': opts.only = take(i).split(',').map(s => s.trim()).filter(Boolean).map(n => n.padStart(4, '0')); i++; break;
      case '--delay-ms': opts.delayMs = Number(take(i)); i++; break;
      case '--timeout-ms': opts.timeoutMs = Number(take(i)); i++; break;
      case '--log': opts.log = take(i); i++; break;
      case '--ca': opts.ca = take(i); i++; break;
      case '--insecure-tls': opts.insecureTls = true; break;
      case '--allow-host-mismatch': opts.allowHostMismatch = true; break;
      case '--dry-run': opts.dryRun = true; break;
      case '-h': case '--help': opts.help = true; break;
      default: throw new Error(`不明なオプション: ${a}`);
    }
  }
  return opts;
}

function splitPair(text, flag) {
  const i = text.indexOf('=');
  if (i <= 0) throw new Error(`${flag} は NAME=値 の形で指定してください`);
  return [normalizeName(text.slice(0, i)), text.slice(i + 1)];
}

function normalizeName(name) {
  const n = name.trim().replace(/^<|>$/g, '');
  if (!/^[A-Z][A-Z0-9_]*$/.test(n)) throw new Error(`置換値の名前は英大文字・数字・_ で指定してください: ${name}`);
  return n;
}

function parseCapture(text) {
  const m = /^([^=]+)=(\d+):(.+)$/.exec(text);
  if (!m) throw new Error('--capture は NAME=番号:場所 の形で指定してください（例 TOKEN=0001:token）');
  return { name: normalizeName(m[1]), file: m[2].padStart(4, '0'), where: m[3] };
}

// HTTP/1.1のテキストを、要求行・ヘッダー・本文に分ける。改行はCRLFでもLFでもよい。
function parseHttp(text) {
  const sep = /\r?\n\r?\n/.exec(text);
  const head = sep ? text.slice(0, sep.index) : text;
  const body = sep ? text.slice(sep.index + sep[0].length) : '';
  const lines = head.split(/\r?\n/);
  const m = /^(\S+)\s+(\S+)(?:\s+HTTP\/\d(?:\.\d)?)?$/.exec(lines[0].trim());
  if (!m) throw new Error(`要求行を読めません: ${lines[0]}`);
  const headers = [];
  for (const line of lines.slice(1)) {
    if (!line.trim()) continue;
    const i = line.indexOf(':');
    if (i <= 0) throw new Error(`ヘッダーを読めません: ${line}`);
    headers.push([line.slice(0, i).trim(), line.slice(i + 1).trim()]);
  }
  return { method: m[1], target: m[2], headers, body };
}

function findPlaceholders(text) {
  return [...new Set([...text.matchAll(PLACEHOLDER)].map(m => m[1]))];
}

function fillPlaceholders(text, values) {
  return text.replace(PLACEHOLDER, (all, name) => (Object.prototype.hasOwnProperty.call(values, name) ? String(values[name]) : all));
}

function extractValue(where, response) {
  if (where.toLowerCase().startsWith('header:')) {
    const name = where.slice(7).trim().toLowerCase();
    const v = response.headers[name];
    return Array.isArray(v) ? v[0] : v;
  }
  let node;
  try { node = JSON.parse(response.body); } catch { return undefined; }
  for (const key of where.split('.')) {
    if (node === null || node === undefined) return undefined;
    node = node[key];
  }
  return node === null || node === undefined || typeof node === 'object' ? undefined : String(node);
}

function loadValues(opts, env) {
  const values = {};
  if (opts.valuesFile) {
    const raw = JSON.parse(fs.readFileSync(opts.valuesFile, 'utf8').replace(/^﻿/, ''));
    for (const [k, v] of Object.entries(raw)) values[normalizeName(k)] = String(v);
  }
  for (const [k, v] of opts.sets) values[k] = v;
  for (const [k, name] of opts.envs) {
    if (env[name] === undefined || env[name] === '') throw new Error(`環境変数 ${name} が設定されていません（${k} に使います）`);
    values[k] = env[name];
  }
  return values;
}

function listRequestFiles(dir) {
  const requestsDir = fs.existsSync(path.join(dir, 'requests')) ? path.join(dir, 'requests') : dir;
  return fs.readdirSync(requestsDir).filter(f => /\.http$/i.test(f)).sort().map(f => ({ id: path.basename(f, path.extname(f)), file: path.join(requestsDir, f) }));
}

// 送る前に、各要求で足りない置換値を調べる。--capture の値は、取り出す要求より後でだけ使える。
function plan(files, values, captures) {
  const known = new Set(Object.keys(values));
  const missing = [];
  for (const f of files) {
    const names = findPlaceholders(f.text);
    const lack = names.filter(n => !known.has(n));
    if (lack.length) missing.push({ id: f.id, names: lack });
    for (const c of captures) if (c.file === f.id) known.add(c.name);
  }
  return missing;
}

function originParts(origin) {
  const u = new URL(origin);
  if (!['http:', 'https:'].includes(u.protocol) || (u.pathname !== '/' && u.pathname !== '') || u.search) throw new Error(`--origin はスキーム・ホスト・ポートだけで指定してください: ${origin}`);
  const secure = u.protocol === 'https:';
  const port = Number(u.port || (secure ? 443 : 80));
  return { secure, hostname: u.hostname, port, hostHeader: u.port ? `${u.hostname}:${u.port}` : u.hostname, origin: `${u.protocol}//${u.host}` };
}

function buildRequest(req, target) {
  const headers = [];
  let hadLength = false;
  for (const [k, v] of req.headers) {
    const lk = k.toLowerCase();
    if (lk === 'host') continue;
    if (lk === 'content-length') { hadLength = true; continue; }
    headers.push([k, v]);
  }
  const body = Buffer.from(req.body || '', 'utf8');
  if (body.length || hadLength || !['GET', 'HEAD', 'DELETE', 'OPTIONS'].includes(req.method.toUpperCase())) headers.push(['Content-Length', String(body.length)]);
  headers.unshift(['Host', target.hostHeader]);
  return { headers, body };
}

function send(req, target, opts) {
  const proxy = new URL(opts.proxy);
  const { headers, body } = buildRequest(req, target);
  const flat = [];
  for (const [k, v] of headers) flat.push(k, v);
  return new Promise((resolve, reject) => {
    const finish = res => {
      const chunks = [];
      res.on('data', c => chunks.push(c));
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: Buffer.concat(chunks).toString('utf8') }));
      res.on('error', reject);
    };
    const timeout = r => r.setTimeout(opts.timeoutMs, () => r.destroy(new Error('timeout')));
    if (!target.secure) {
      const r = http.request({ host: proxy.hostname, port: Number(proxy.port || 80), method: req.method, path: target.origin + req.target, headers: flat, setHost: false }, finish);
      r.on('error', reject); timeout(r); r.end(body);
      return;
    }
    const connect = http.request({ host: proxy.hostname, port: Number(proxy.port || 80), method: 'CONNECT', path: `${target.hostname}:${target.port}`, headers: { Host: `${target.hostname}:${target.port}` } });
    connect.on('error', reject); timeout(connect);
    connect.on('connect', (res, socket) => {
      if (res.statusCode !== 200) { socket.destroy(); reject(new Error(`ProxyがCONNECTを拒否しました（${res.statusCode}）`)); return; }
      const secureSocket = tls.connect({ socket, servername: target.hostname, ca: opts.caData, rejectUnauthorized: !opts.insecureTls });
      const r = https.request({ method: req.method, path: req.target, headers: flat, setHost: false, createConnection: () => secureSocket, agent: false }, finish);
      r.on('error', reject); timeout(r); r.end(body);
    });
    connect.end();
  });
}

function readCa(file) {
  const data = fs.readFileSync(file);
  if (data.includes('-----BEGIN')) return data;
  return `-----BEGIN CERTIFICATE-----\n${data.toString('base64').replace(/.{64}/g, '$&\n')}\n-----END CERTIFICATE-----\n`;
}

async function run(opts, io = { env: process.env, out: console.log, err: console.error }) {
  if (!opts.requests || !opts.origin) throw new Error('--requests と --origin は必須です');
  const target = originParts(opts.origin);
  const values = loadValues(opts, io.env);
  let files = listRequestFiles(opts.requests).map(f => ({ ...f, text: fs.readFileSync(f.file, 'utf8').replace(/^﻿/, '') }));
  if (!files.length) throw new Error('.http ファイルが見つかりません');
  if (opts.only) files = files.filter(f => opts.only.includes(f.id));
  for (const c of opts.captures) if (!files.some(f => f.id === c.file)) throw new Error(`--capture の番号 ${c.file} は送る対象にありません`);

  for (const f of files) {
    const host = parseHttp(f.text).headers.find(([k]) => k.toLowerCase() === 'host');
    if (host && host[1].toLowerCase() !== target.hostHeader.toLowerCase() && !opts.allowHostMismatch)
      throw new Error(`${f.id}.http のHost（${host[1]}）が --origin（${target.hostHeader}）と違います。対象を確かめ、正しければ --allow-host-mismatch を付けてください`);
  }
  const missing = plan(files, values, opts.captures);
  if (missing.length) {
    for (const m of missing) io.err(`置換値が足りません: ${m.id}.http → ${m.names.map(n => `<${n}>`).join(', ')}`);
    return { sent: [], missing };
  }
  if (opts.dryRun) {
    for (const f of files) { const r = parseHttp(f.text); io.out(`[dry-run] ${f.id} ${r.method} ${r.target.split('?')[0]}`); }
    return { sent: [], missing };
  }
  if (target.secure && opts.ca) opts.caData = readCa(opts.ca);
  if (target.secure && !opts.caData && !opts.insecureTls) throw new Error('HTTPSの対象では --ca（BurpのCA証明書）か --insecure-tls を指定してください');

  const sent = [];
  for (let i = 0; i < files.length; i++) {
    const f = files[i];
    const req = parseHttp(fillPlaceholders(f.text, values));
    const started = Date.now();
    let res, error;
    try { res = await send(req, target, opts); } catch (e) { error = e.message; }
    const row = { at: new Date().toISOString(), id: f.id, method: req.method, path: req.target.split('?')[0], query: req.target.includes('?'), status: res ? res.status : null, responseBytes: res ? Buffer.byteLength(res.body) : null, ms: Date.now() - started, error };
    sent.push(row);
    if (opts.log) fs.appendFileSync(opts.log, JSON.stringify(row) + '\n');
    io.out(`${f.id} ${req.method} ${row.path}${row.query ? '?…' : ''} -> ${res ? res.status : 'error: ' + error}`);
    for (const c of opts.captures.filter(c => c.file === f.id)) {
      const v = res ? extractValue(c.where, res) : undefined;
      if (v === undefined) { io.err(`${f.id} の応答から <${c.name}>（${c.where}）を取り出せませんでした。ここで止めます`); return { sent, missing, stopped: f.id }; }
      values[c.name] = v;
      io.out(`  <${c.name}> を取得しました（値は表示しません）`);
    }
    if (opts.delayMs > 0 && i < files.length - 1) await new Promise(r => setTimeout(r, opts.delayMs));
  }
  return { sent, missing };
}

if (require.main === module) {
  let opts;
  try { opts = parseArgs(process.argv.slice(2)); } catch (e) { console.error(e.message); console.error(USAGE); process.exit(2); }
  if (opts.help) { console.log(USAGE); process.exit(0); }
  run(opts).then(r => {
    if (r.missing.length || r.stopped) process.exit(1);
    const failed = r.sent.filter(s => s.error).length;
    if (!opts.dryRun) console.log(`送信 ${r.sent.length} 件（通信エラー ${failed} 件）`);
  }).catch(e => { console.error(e.message); process.exit(1); });
}

module.exports = { parseArgs, parseHttp, findPlaceholders, fillPlaceholders, extractValue, plan, originParts, buildRequest, run };
