import test from 'node:test';
import assert from 'node:assert/strict';
import worker from './worker.mjs';

const env = { PROXY_TOKEN: 'test-token' };
const target = 'https://github.com/owner/repo/releases/download/v1/file.exe';
const url = `https://proxy.example/download?url=${encodeURIComponent(target)}`;
const request = (options = {}) => new Request(url, { headers: { Authorization: 'Bearer test-token', ...options } });

test('requires a configured token and valid authorization', async () => {
  assert.equal((await worker.fetch(request(), {})).status, 503);
  assert.equal((await worker.fetch(new Request(url), env)).status, 401);
});

test('authenticated health check identifies the proxy without fetching an upstream', async () => {
  const health = 'https://proxy.example/health';
  assert.equal((await worker.fetch(new Request(health), env)).status, 401);
  const result = await worker.fetch(new Request(health, { headers: { Authorization: 'Bearer test-token' } }), env);
  assert.equal(result.status, 200);
  assert.deepEqual(await result.json(), { service: 'simple-downloader-proxy', version: 1 });
  assert.equal(result.headers.get('cache-control'), 'private, no-store');
  const head = await worker.fetch(new Request(health, { method: 'HEAD', headers: { Authorization: 'Bearer test-token' } }), env);
  assert.equal(head.status, 200);
  assert.equal(await head.text(), '');
});

test('rejects local addresses and embedded credentials', async () => {
  for (const input of ['http://127.0.0.1/file', 'http://192.168.1.1/file', 'https://localhost/file', 'https://[::1]/file', 'https://user:pass@example.com/file']) {
    const bad = `https://proxy.example/download?url=${encodeURIComponent(input)}`;
    assert.equal((await worker.fetch(new Request(bad, { headers: { Authorization: 'Bearer test-token' } }), env)).status, 400, input);
  }
});

test('streams release responses and forwards range without credentials', async () => {
  const originalFetch = globalThis.fetch;
  const calls = [];
  globalThis.fetch = async (targetUrl, options) => {
    calls.push({ targetUrl: targetUrl.toString(), options });
    if (calls.length === 1) return new Response(null, { status: 302, headers: { location: 'https://downloads.example.com/file' } });
    return new Response('abc', { status: 206, headers: { 'content-range': 'bytes 5-7/8', 'content-length': '3', 'content-type': 'application/octet-stream' } });
  };
  try {
    const result = await worker.fetch(request({ Range: 'bytes=5-' }), env);
    assert.equal(result.status, 206);
    assert.equal(result.headers.get('content-range'), 'bytes 5-7/8');
    assert.equal(await result.text(), 'abc');
    assert.equal(calls.length, 2);
    assert.equal(calls[1].options.headers.get('range'), 'bytes=5-');
    assert.equal(calls[1].options.headers.get('accept-encoding'), 'identity');
    assert.equal(calls[1].options.headers.get('authorization'), null);
  } finally { globalThis.fetch = originalFetch; }
});

test('rejects ranges for content types that may be transparently compressed', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => new Response('abc', { status: 206, headers: { 'content-type': 'text/plain', 'content-range': 'bytes 5-7/8' } });
  try { assert.equal((await worker.fetch(request({ Range: 'bytes=5-' }), env)).status, 502); }
  finally { globalThis.fetch = originalFetch; }
});

test('rejects redirects to local addresses', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => new Response(null, { status: 302, headers: { location: 'http://127.0.0.1/private' } });
  try { assert.equal((await worker.fetch(request(), env)).status, 502); }
  finally { globalThis.fetch = originalFetch; }
});

test('accepts public HTTP origins', async () => {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => new Response('public file');
  try {
    const publicUrl = `https://proxy.example/download?url=${encodeURIComponent('http://example.com/file')}`;
    const response = await worker.fetch(new Request(publicUrl, { headers: { Authorization: 'Bearer test-token' } }), env);
    assert.equal(await response.text(), 'public file');
  } finally { globalThis.fetch = originalFetch; }
});
