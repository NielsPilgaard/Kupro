// Paths as patterns: IDs, keys and query values never reach a report (task 047 §1).

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const NUMBER = /^\d+$/;
const HEX = /^[0-9a-f]{12,}$/i;
// An issue key like WEB-12, or any word ending in a number after a dash.
const KEY = /^[A-Za-z][A-Za-z0-9]*-\d+$/;
// Opaque tokens: long, with both letters and digits (ULIDs, base62 ids, hashes).
const TOKEN = /^(?=.*\d)(?=.*[A-Za-z])[A-Za-z0-9_-]{10,}$/;
// Dotted tokens such as JWTs: three base64url parts.
const DOTTED = /^[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}$/;

/** One path segment as a pattern: `:id`, `:key` or the segment itself. */
export function segmentPattern(segment: string): string {
  let decoded = segment;
  try {
    decoded = decodeURIComponent(segment);
  } catch {
    // Not valid percent-encoding: judge it as it is.
  }
  if (decoded === '') return decoded;
  if (UUID.test(decoded) || NUMBER.test(decoded) || HEX.test(decoded) || TOKEN.test(decoded) || DOTTED.test(decoded) || decoded.includes('@')) {
    return ':id';
  }
  if (KEY.test(decoded)) return ':key';
  return segment;
}

/** `/acme/issues/WEB-12?sort=due&q=x#top` → `/acme/issues/:key?sort&q`. A `#/…` hash route keeps its pattern. */
export function pathPattern(url: string, base = 'http://localhost'): string {
  let parsed: URL;
  try {
    parsed = new URL(url, base);
  } catch {
    return '';
  }
  const path = parsed.pathname.split('/').map(segmentPattern).join('/');
  // A key can be a token itself (`/verify?eyJhbGci…`): keys go through the same pattern as segments.
  const keys = [...new Set([...parsed.searchParams.keys()].map(segmentPattern))];
  const query = keys.length ? `?${keys.join('&')}` : '';
  const hash = parsed.hash.startsWith('#/') ? `#${pathPattern(parsed.hash.slice(1), base)}` : '';
  return path + query + hash;
}

/** A request's URL for the log: the pattern, with the host when it is another site's. */
export function requestPattern(url: string, origin: string): string {
  let parsed: URL;
  try {
    parsed = new URL(url, origin);
  } catch {
    return '';
  }
  // A data: or blob: URL is its content: name only the scheme and type.
  if (parsed.protocol === 'data:') return `data:${parsed.pathname.split(/[;,]/)[0]}`;
  if (parsed.protocol === 'blob:') return 'blob:';
  const pattern = pathPattern(parsed.pathname + parsed.search);
  return parsed.origin === origin ? pattern : parsed.host + pattern;
}
