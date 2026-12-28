import assert from 'node:assert/strict';
import { test } from 'node:test';
import { isProtectedPath, isTrustedRequest } from '../../src/server/request-origin-guard';

const PORT = 3100;
const host = 'localhost:3100';

const trusted: Array<[string, Record<string, string>]> = [
  ["Studio's own page", { host, origin: 'http://localhost:3100', 'sec-fetch-site': 'same-origin' }],
  ["a GET from Studio's own page, which has no Origin", { host, 'sec-fetch-site': 'same-origin' }],
  ['a URL that the user typed', { host, 'sec-fetch-site': 'none' }],
  ["Electron's main process, which sends no browser headers", { host }],
  ['a page opened through the loopback address', { host: '127.0.0.1:3100', origin: 'http://127.0.0.1:3100' }],
  ["a same-origin Referer from an older browser", { host, referer: 'http://localhost:3100/panels/diagram' }],
];
for (const [name, headers] of trusted) {
  test(`accepts ${name}`, () => assert.equal(isTrustedRequest(headers, PORT), true));
}

const untrusted: Array<[string, Record<string, string>]> = [
  ['a cross-origin request', { host, origin: 'https://evil.example' }],
  ['a sandboxed page with an opaque origin', { host, origin: 'null' }],
  ['another port on localhost', { host, origin: 'http://localhost:4000', 'sec-fetch-site': 'same-site' }],
  ['a cross-site image or script, which has no Origin', { host, 'sec-fetch-site': 'cross-site' }],
  ['a no-Origin GET from another port on localhost', { host, 'sec-fetch-site': 'same-site' }],
  ['a cross-origin Referer', { host, referer: 'https://evil.example/page' }],
  ['a rebound DNS name', { host: 'evil.example:3100', origin: 'http://evil.example:3100', 'sec-fetch-site': 'same-origin' }],
  ['a hostname that only starts with localhost', { host: 'localhost.evil.example:3100' }],
  ['a request with no Host', {}],
];
for (const [name, headers] of untrusted) {
  test(`rejects ${name}`, () => assert.equal(isTrustedRequest(headers, PORT), false));
}

test('protects every API route and the language server, however the path is written', () => {
  for (const url of ['/api/workspace', '/api/document?path=a', '/lsp', '//api/generate', '/%61pi/generate', '/API/generate', '/./api/generate', '/x/../api/generate', '/%E0%A4%A']) {
    assert.equal(isProtectedPath(url), true, url);
  }
});

test('leaves pages and static files open', () => {
  for (const url of ['/', '/panels/diagram', '/_next/static/chunk.js', '/icon', '/apiary', '/?next=/api/generate']) {
    assert.equal(isProtectedPath(url), false, url);
  }
});
