// tools/burp-send-requests.cjs と tools/burp-scope-proxy.cjs のテスト。
// 実行: node --test Tests/node
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const http = require('http');
const net = require('net');

const sender = require('../../tools/burp-send-requests.cjs');
const scope = require('../../tools/burp-scope-proxy.cjs');

const listen = server => new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve(server.address().port)));
const close = server => new Promise(resolve => server.close(() => resolve()));
const quiet = { env: {}, out: () => {}, err: () => {} };

function fakeTarget(received) {
  return http.createServer((req, res) => {
    const chunks = [];
    req.on('data', c => chunks.push(c));
    req.on('end', () => {
      const body = Buffer.concat(chunks).toString('utf8');
      received.push({ method: req.method, url: req.url, headers: req.headers, body });
      res.setHeader('content-type', 'application/json');
      if (req.url === '/auth/login') res.end(JSON.stringify({ data: { token: 'secret-token-123' } }));
      else res.end(JSON.stringify({ ok: true }));
    });
  });
}

function exportDir(files) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'sp-burp-tools-'));
  fs.mkdirSync(path.join(dir, 'requests'));
  for (const [name, text] of Object.entries(files)) fs.writeFileSync(path.join(dir, 'requests', name), text);
  return dir;
}

test('parseHttp reads CRLF and LF requests and keeps the body', () => {
  const crlf = sender.parseHttp('POST /a?b=1 HTTP/1.1\r\nHost: x.test\r\nContent-Type: application/json\r\n\r\n{"k":"v"}');
  assert.equal(crlf.method, 'POST');
  assert.equal(crlf.target, '/a?b=1');
  assert.deepEqual(crlf.headers, [['Host', 'x.test'], ['Content-Type', 'application/json']]);
  assert.equal(crlf.body, '{"k":"v"}');
  const lf = sender.parseHttp('GET /only HTTP/1.1\nHost: x.test\n');
  assert.equal(lf.body, '');
  assert.throws(() => sender.parseHttp('not a request line at all'), /要求行/);
});

test('placeholders are found, filled, and unknown ones are left as they are', () => {
  const text = 'GET /v/<VEHICLE_ID>?q=<Q> HTTP/1.1\nAuthorization: Bearer <TOKEN>\n\n<b>html</b>';
  assert.deepEqual(sender.findPlaceholders(text), ['VEHICLE_ID', 'Q', 'TOKEN']);
  assert.equal(sender.fillPlaceholders('<A>-<B>', { A: '1' }), '1-<B>');
});

test('extractValue reads JSON paths and headers', () => {
  const res = { headers: { 'x-token': 'h1' }, body: JSON.stringify({ data: { items: [{ id: 7 }] }, token: 't' }) };
  assert.equal(sender.extractValue('token', res), 't');
  assert.equal(sender.extractValue('data.items.0.id', res), '7');
  assert.equal(sender.extractValue('header:X-Token', res), 'h1');
  assert.equal(sender.extractValue('data', res), undefined);
  assert.equal(sender.extractValue('missing.path', res), undefined);
});

test('plan reports missing values and treats captured values as available after their request', () => {
  const files = [
    { id: '0001', text: 'GET /<A> HTTP/1.1\n\n' },
    { id: '0002', text: 'GET /<TOKEN>/<B> HTTP/1.1\n\n' }
  ];
  const missing = sender.plan(files, { A: '1' }, [{ name: 'TOKEN', file: '0001', where: 'token' }]);
  assert.deepEqual(missing, [{ id: '0002', names: ['B'] }]);
  const early = sender.plan([{ id: '0001', text: 'GET /<TOKEN> HTTP/1.1\n\n' }], {}, [{ name: 'TOKEN', file: '0001', where: 'token' }]);
  assert.deepEqual(early, [{ id: '0001', names: ['TOKEN'] }]);
});

test('parseArgs normalises names and rejects malformed options', () => {
  const o = sender.parseArgs(['--requests', 'r', '--origin', 'http://h:1', '--set', '<VIN>=abc', '--set-env', 'PASSWORD=MY_PW', '--capture', 'TOKEN=1:data.token', '--only', '1,02']);
  assert.deepEqual(o.sets, [['VIN', 'abc']]);
  assert.deepEqual(o.envs, [['PASSWORD', 'MY_PW']]);
  assert.deepEqual(o.captures, [{ name: 'TOKEN', file: '0001', where: 'data.token' }]);
  assert.deepEqual(o.only, ['0001', '0002']);
  assert.throws(() => sender.parseArgs(['--set', 'lower=1']), /英大文字/);
  assert.throws(() => sender.parseArgs(['--capture', 'TOKEN']), /NAME=番号:場所/);
  assert.throws(() => sender.originParts('http://h:1/path'), /スキーム・ホスト・ポート/);
});

test('requests go through the proxy with filled values, captured token and corrected Content-Length; logs keep no values', async () => {
  const received = [];
  const target = fakeTarget(received);
  const targetPort = await listen(target);
  const records = [];
  const proxyLog = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'sp-proxy-')), 'proxy.jsonl');
  const proxy = scope.createProxy({ allow: [scope.parseAllow(`http://127.0.0.1:${targetPort}`)], log: proxyLog, onRecord: r => records.push(r) });
  const proxyPort = await listen(proxy);
  const host = `127.0.0.1:${targetPort}`;
  const dir = exportDir({
    '0001.http': `POST /auth/login HTTP/1.1\r\nHost: ${host}\r\nContent-Type: application/json\r\nContent-Length: 1\r\n\r\n{"email":"<EMAIL>","password":"<PASSWORD>"}`,
    '0002.http': `GET /vehicles/<VEHICLE_ID>?vin=<VIN> HTTP/1.1\r\nHost: ${host}\r\nAuthorization: Bearer <TOKEN>\r\n\r\n`,
    '0003.http': `PUT /items/1 HTTP/1.1\r\nHost: ${host}\r\nContent-Type: application/json\r\n\r\n{"name":"日本語"}`
  });
  const log = path.join(dir, 'send.jsonl');
  try {
    const opts = sender.parseArgs(['--requests', dir, '--origin', `http://${host}`, '--proxy', `http://127.0.0.1:${proxyPort}`,
      '--set', 'EMAIL=user@example.test', '--set-env', 'PASSWORD=SP_TEST_PASSWORD', '--set', 'VEHICLE_ID=v-1', '--set', 'VIN=VIN123',
      '--capture', 'TOKEN=0001:data.token', '--delay-ms', '0', '--log', log]);
    const result = await sender.run(opts, { ...quiet, env: { SP_TEST_PASSWORD: 'pw-not-in-logs' } });
    assert.equal(result.missing.length, 0);
    assert.deepEqual(result.sent.map(s => s.status), [200, 200, 200]);

    assert.equal(received.length, 3);
    assert.deepEqual(JSON.parse(received[0].body), { email: 'user@example.test', password: 'pw-not-in-logs' });
    assert.equal(received[0].headers['content-length'], String(Buffer.byteLength(received[0].body)));
    assert.equal(received[1].url, '/vehicles/v-1?vin=VIN123');
    assert.equal(received[1].headers.authorization, 'Bearer secret-token-123');
    assert.equal(received[1].headers.host, host);
    assert.equal(received[2].headers['content-length'], String(Buffer.byteLength('{"name":"日本語"}')));

    const sendLog = fs.readFileSync(log, 'utf8');
    await new Promise(r => setTimeout(r, 50));
    const proxyText = fs.readFileSync(proxyLog, 'utf8');
    for (const secret of ['pw-not-in-logs', 'secret-token-123', 'VIN123', 'user@example.test'])
      for (const text of [sendLog, proxyText, JSON.stringify(result)]) assert.ok(!text.includes(secret), `記録に値が残っています: ${secret}`);
    assert.equal(records.filter(r => !r.blocked).length, 3);
    assert.equal(records[1].path, '/vehicles/v-1');
    assert.equal(records[1].query, true);
  } finally {
    await close(proxy); await close(target);
  }
});

test('nothing is sent when a placeholder is missing or the Host does not match --origin', async () => {
  const received = [];
  const target = fakeTarget(received);
  const port = await listen(target);
  const dir = exportDir({ '0001.http': `GET /a/<ID> HTTP/1.1\nHost: 127.0.0.1:${port}\n\n` });
  try {
    const missing = await sender.run(sender.parseArgs(['--requests', dir, '--origin', `http://127.0.0.1:${port}`, '--proxy', `http://127.0.0.1:${port}`]), quiet);
    assert.deepEqual(missing.missing, [{ id: '0001', names: ['ID'] }]);
    await assert.rejects(sender.run(sender.parseArgs(['--requests', dir, '--origin', 'http://other.test', '--set', 'ID=1']), quiet), /Host/);
    await assert.rejects(sender.run(sender.parseArgs(['--requests', dir, '--origin', `http://127.0.0.1:${port}`, '--set-env', 'ID=NOT_SET']), quiet), /環境変数 NOT_SET/);
    const dry = await sender.run(sender.parseArgs(['--requests', dir, '--origin', `http://127.0.0.1:${port}`, '--set', 'ID=1', '--dry-run']), quiet);
    assert.equal(dry.sent.length, 0);
    assert.equal(received.length, 0);
  } finally { await close(target); }
});

test('the scope proxy blocks requests and tunnels outside the allowed origins', async () => {
  const records = [];
  const proxy = scope.createProxy({ allow: [scope.parseAllow('http://127.0.0.1:9'), scope.parseAllow('https://allowed.test:443')], onRecord: r => records.push(r) });
  const port = await listen(proxy);
  try {
    const status = await new Promise((resolve, reject) => {
      http.request({ host: '127.0.0.1', port, path: 'http://other.test/secret?x=1', method: 'GET' }, res => { res.resume(); resolve(res.statusCode); }).on('error', reject).end();
    });
    assert.equal(status, 403);
    const reply = await new Promise((resolve, reject) => {
      const s = net.connect(port, '127.0.0.1', () => s.write('CONNECT telemetry.example.test:443 HTTP/1.1\r\nHost: telemetry.example.test:443\r\n\r\n'));
      s.on('data', d => { resolve(d.toString()); s.destroy(); }); s.on('error', reject);
    });
    assert.match(reply, /403/);
    assert.deepEqual(records.map(r => [r.method, r.blocked]), [['GET', true], ['CONNECT', true]]);
    assert.ok(!records[0].url.includes('x=1'));
    assert.equal(scope.isAllowedConnect([scope.parseAllow('https://allowed.test')], 'allowed.test:443'), true);
    assert.equal(scope.isAllowedConnect([scope.parseAllow('http://allowed.test')], 'allowed.test:80'), false);
  } finally { await close(proxy); }
});

test('the scope proxy tunnels CONNECT to an allowed https origin', async () => {
  const echo = net.createServer(s => s.on('data', d => s.write(d)));
  const echoPort = await listen(echo);
  const proxy = scope.createProxy({ allow: [scope.parseAllow(`https://127.0.0.1:${echoPort}`)] });
  const port = await listen(proxy);
  try {
    const got = await new Promise((resolve, reject) => {
      const s = net.connect(port, '127.0.0.1', () => s.write(`CONNECT 127.0.0.1:${echoPort} HTTP/1.1\r\n\r\n`));
      let buf = '';
      s.on('data', d => {
        buf += d.toString();
        if (buf.includes('200 Connection Established') && !buf.includes('ping')) s.write('ping');
        if (buf.includes('ping')) { resolve(buf); s.destroy(); }
      });
      s.on('error', reject);
    });
    assert.match(got, /200 Connection Established/);
    assert.match(got, /ping/);
  } finally { await close(proxy); await close(echo); }
});
