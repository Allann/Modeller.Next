import type { IncomingHttpHeaders } from 'node:http';

// Local Studio's server can read and write workspace files and run the generator, so a request
// must come from Studio's own page. Binding to localhost does not give that: any web page that is
// open in the user's browser can also send requests to localhost. See finding 1 in
// docs/security/electron-threat-model.md and issue #150.
const LOOPBACK_HOSTNAMES = new Set(['localhost', '127.0.0.1', '[::1]']);

/** Returns true for the paths that must only be used by Studio's own page: every API route and the
 * language-server WebSocket. The path is normalised first, so an encoded or doubled separator
 * cannot hide a protected route; a path that cannot be decoded is treated as protected. */
export function isProtectedPath(requestUrl: string): boolean {
  const [rawPath] = requestUrl.split(/[?#]/, 1);
  let decoded: string;
  try {
    decoded = decodeURIComponent(rawPath);
  } catch {
    return true;
  }
  const [firstSegment] = decoded.toLowerCase().split(/[\\/]+/).filter((segment) => segment && segment !== '.');
  return firstSegment === 'api' || firstSegment === 'lsp' || decoded.split(/[\\/]+/).includes('..');
}

/** Returns true when the request came from Studio's own page, or from a client that is not a
 * browser (Electron's main process and command-line tools send none of these headers). */
export function isTrustedRequest(headers: IncomingHttpHeaders, port: number): boolean {
  // A page on another domain can point that domain's DNS at 127.0.0.1. Its requests are then
  // same-origin to the browser, and only the Host header shows the difference.
  const ownOrigin = headers.host === undefined ? undefined : loopbackOrigin(headers.host, port);
  if (!ownOrigin) return false;

  if (headers.origin !== undefined) return headers.origin === ownOrigin;

  // Browsers send no Origin with a simple GET (for example an <img> that points at
  // /api/generate), but they do send Sec-Fetch-Site. 'same-site' is not sufficient: a different
  // port on localhost is the same site. 'none' is a URL that the user typed.
  const fetchSite = headers['sec-fetch-site'];
  if (fetchSite !== undefined) return fetchSite === 'same-origin' || fetchSite === 'none';

  if (headers.referer !== undefined) return originOf(headers.referer) === ownOrigin;
  return true;
}

function loopbackOrigin(host: string, port: number): string | undefined {
  const origin = originOf(`http://${host}`);
  if (!origin) return undefined;
  const url = new URL(origin);
  return LOOPBACK_HOSTNAMES.has(url.hostname) && Number(url.port || 80) === port ? origin : undefined;
}

function originOf(url: string): string | undefined {
  try {
    return new URL(url).origin;
  } catch {
    return undefined;
  }
}
