import { test, expect, type Page, type Route } from '@playwright/test';
import type { InitiativeSessionDto } from '../../src/lib/initiativeTypes';

// Issue #148: several triggers can refetch an Initiative session at the same time, so an older
// response can arrive after a newer one. Modeller.Api is mocked via page.route, the same way
// RoleScopedSessionCredentials.spec.ts does it, which also gives control of the response order.

const SESSION_ID = '44444444-4444-4444-4444-444444444444';
const API_BASE_URL = 'http://localhost:8080';
const OLD_REQUEST = 'Old change request';
const NEW_REQUEST = 'New change request';

function session(originalChangeRequest: string): InitiativeSessionDto {
  return {
    id: SESSION_ID,
    originalChangeRequest,
    participants: [
      { id: 'fac-1', displayName: 'Fiona Facilitator', role: 'Facilitator' },
      { id: 'de-1', displayName: 'Derek Expert', role: 'DomainExpert' },
    ],
    questions: [],
    responses: [],
    selectedInterventions: [],
    gateOverrides: [],
    latestDiscoveryGateEvaluation: null,
    latestShapeGateEvaluation: null,
    finalization: null,
  };
}

/** Opens the cockpit so that the page-load requests stay pending while a later request succeeds.
 * Returns the pending requests, for the test to answer last. */
async function openWithSupersededRequests(page: Page): Promise<Route[]> {
  const superseded: Route[] = [];
  let phase: 'hold' | 'answer' | 'silent' = 'hold';
  await page.route(`${API_BASE_URL}/**`, async (route) => {
    const { pathname } = new URL(route.request().url());
    if (pathname === '/v1/initiative/agent-status') {
      return route.fulfill({ json: { available: false, model: null, requiresApiKey: true, freeModel: null } });
    }
    if (pathname !== `/v1/initiative/${SESSION_ID}`) {
      return route.fulfill({ status: 404, json: { code: 'NotMocked', message: pathname } });
    }
    if (phase === 'hold') { superseded.push(route); return; }
    if (phase === 'answer') { phase = 'silent'; return route.fulfill({ json: session(NEW_REQUEST) }); }
    // Later polls get no answer, so they cannot repair a stale page before the test looks at it.
  });

  await page.goto(`/initiative/${SESSION_ID}?credential=facilitator-credential-token`);
  await expect.poll(() => superseded.length).toBeGreaterThan(0);
  phase = 'answer';
  await page.evaluate(() => window.dispatchEvent(new Event('online')));
  await expect(page.getByRole('heading', { name: NEW_REQUEST })).toBeVisible();
  return superseded;
}

async function answer(page: Page, routes: Route[], response: Parameters<Route['fulfill']>[0]) {
  for (const route of routes) {
    const finished = page.waitForEvent('requestfinished', (request) => request === route.request());
    await route.fulfill(response);
    await finished;
  }
  // Gives React time to render whatever the hook did with the response.
  await page.waitForTimeout(250);
}

test.describe('Overlapping Initiative refetches', () => {
  test('a slow, older response does not replace newer data', async ({ page }) => {
    const superseded = await openWithSupersededRequests(page);

    await answer(page, superseded, { json: session(OLD_REQUEST) });

    expect(await page.getByRole('heading', { name: NEW_REQUEST }).count()).toBe(1);
    expect(await page.getByRole('heading', { name: OLD_REQUEST }).count()).toBe(0);
  });

  test('a slow, older error does not hide newer data', async ({ page }) => {
    const superseded = await openWithSupersededRequests(page);

    await answer(page, superseded, { status: 500, json: { code: 'Failed', message: 'Old request failed' } });

    expect(await page.getByRole('heading', { name: NEW_REQUEST }).count()).toBe(1);
    expect(await page.getByText('Old request failed').count()).toBe(0);
  });
});
