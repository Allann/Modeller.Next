import { test, expect, type Page } from '@playwright/test';

// The Vercel Analytics script sends the complete page URL, and an Initiative link has its access
// credential in the query string. The real script is blocked here, so the queue that the page fills
// for it stays readable; the test then calls the registered beforeSend as the script does.

const INITIATIVE = '/initiative/55555555-5555-5555-5555-555555555555';

async function urlSentToAnalytics(page: Page, path: string): Promise<string> {
  await page.route(/va\.vercel-scripts\.com|\/_vercel\/insights\//, (route) => route.abort());
  await page.route('http://localhost:8080/**', (route) => route.fulfill({ status: 404, json: { code: 'NotMocked', message: '' } }));
  await page.goto(path);
  type Queue = { vaq?: [string, unknown][] };
  await page.waitForFunction(() => (window as unknown as Queue).vaq?.some(([name]) => name === 'beforeSend'));
  return page.evaluate(() => {
    const [, beforeSend] = (window as unknown as Queue).vaq!.find(([name]) => name === 'beforeSend')!;
    return (beforeSend as (event: { type: string; url: string }) => { url: string })({ type: 'pageview', url: location.href }).url;
  });
}

test('the Facilitator link does not send its credential or the Initiative ID', async ({ page, baseURL }) => {
  expect(await urlSentToAnalytics(page, `${INITIATIVE}?credential=facilitator-secret`)).toBe(`${baseURL}/initiative/:id`);
});

test('the Domain Expert link does not send its credential or the Initiative ID', async ({ page, baseURL }) => {
  expect(await urlSentToAnalytics(page, `${INITIATIVE}/respond?credential=expert-secret#x`)).toBe(`${baseURL}/initiative/:id/respond`);
});

test('campaign parameters stay', async ({ page, baseURL }) => {
  expect(await urlSentToAnalytics(page, '/?utm_source=news&other=1')).toBe(`${baseURL}/?utm_source=news`);
});
