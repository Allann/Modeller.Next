'use client';

import { Analytics, type BeforeSendEvent } from '@vercel/analytics/next';
import { analyticsUrl } from '@/lib/analyticsUrl';

// At module level, because Analytics registers the function again each time that it changes.
function removePrivateUrlParts(event: BeforeSendEvent): BeforeSendEvent {
  return { ...event, url: analyticsUrl(event.url) };
}

/** Vercel Analytics without the private parts of the page URL. Use this and not Analytics directly. */
export function WebAnalytics() {
  return <Analytics beforeSend={removePrivateUrlParts} />;
}
