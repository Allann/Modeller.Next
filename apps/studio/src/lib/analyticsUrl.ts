/**
 * The page URL that Vercel Analytics is permitted to receive. A share link has the complete model in
 * the fragment (#s=...), and the analytics script sends the complete page URL by default. Only
 * campaign parameters (utm_*) stay; the rest of the query and the fragment are removed. This is a list
 * of what to keep, so a new parameter is private by default.
 */
export function analyticsUrl(pageUrl: string): string {
  const url = new URL(pageUrl);
  for (const name of new Set(url.searchParams.keys())) {
    if (!name.startsWith('utm_')) url.searchParams.delete(name);
  }
  url.hash = '';
  return url.href;
}
