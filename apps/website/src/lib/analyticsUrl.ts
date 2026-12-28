import { normalizedRoute } from './productAnalytics';

/**
 * The page URL that Vercel Analytics is permitted to receive. An Initiative link has its access
 * credential in the query string (?credential=...), and the analytics script sends the complete page
 * URL by default. Only campaign parameters (utm_*) stay; the rest of the query, the fragment, and the
 * Initiative ID are removed. This is a list of what to keep, so a new parameter is private by default.
 */
export function analyticsUrl(pageUrl: string): string {
  const url = new URL(pageUrl);
  url.pathname = normalizedRoute(url.pathname);
  for (const name of new Set(url.searchParams.keys())) {
    if (!name.startsWith('utm_')) url.searchParams.delete(name);
  }
  url.hash = '';
  return url.href;
}
