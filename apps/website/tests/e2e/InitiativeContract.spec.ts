import { test, expect, type Page } from '@playwright/test';
import type { InitiativeSessionDto } from '../../src/lib/initiativeTypes';

// Issue #147: the website checks each Initiative response against the contract that is generated
// from the API's OpenAPI document. Modeller.Api is mocked via page.route, the same way
// RoleScopedSessionCredentials.spec.ts does it.

const SESSION_ID = '55555555-5555-5555-5555-555555555555';
const API_BASE_URL = 'http://localhost:8080';
const UNREADABLE = 'The Modeller API sent an answer that this page cannot read.';

function session(): InitiativeSessionDto {
  return {
    id: SESSION_ID,
    originalChangeRequest: 'Private change request',
    participants: [{ id: 'fac-1', displayName: 'Fiona Facilitator', role: 'Facilitator' }],
    questions: [],
    responses: [],
    selectedInterventions: [],
    gateOverrides: [],
    latestDiscoveryGateEvaluation: null,
    latestShapeGateEvaluation: null,
    finalization: null,
  };
}

async function openCockpit(page: Page, response: { status?: number; json?: unknown; body?: string }) {
  await page.route(`${API_BASE_URL}/**`, async (route) => {
    const { pathname } = new URL(route.request().url());
    if (pathname === '/v1/initiative/agent-status') {
      return route.fulfill({ json: { available: false, model: null, requiresApiKey: true, freeModel: null } });
    }
    if (pathname === `/v1/initiative/${SESSION_ID}`) return route.fulfill(response);
    return route.fulfill({ status: 404, json: { code: 'NotMocked', message: pathname } });
  });
  await page.goto(`/initiative/${SESSION_ID}?credential=facilitator-credential-token`);
}

const alert = (page: Page) => page.locator('p[role="alert"]');

test.describe('Initiative response contract', () => {
  test('accepts a response with a property that the website does not know yet', async ({ page }) => {
    await openCockpit(page, { json: { ...session(), addedLater: true } });

    await expect(page.getByRole('heading', { name: 'Private change request' })).toBeVisible();
  });

  test('reports a missing property, and logs its location but not the content', async ({ page }) => {
    const logged: string[] = [];
    page.on('console', (message) => logged.push(message.text()));
    const { questions: _, ...withoutQuestions } = session();

    await openCockpit(page, { json: withoutQuestions });

    await expect(alert(page)).toContainText(UNREADABLE);
    await expect.poll(() => logged.join('\n')).toContain('questions: invalid_type');
    expect(logged.join('\n')).not.toContain('Private change request');
  });

  test('reports a value that the contract does not permit', async ({ page }) => {
    await openCockpit(page, { json: { ...session(), participants: [{ id: 'x', displayName: 'X', role: 'Owner' }] } });

    await expect(alert(page)).toContainText(UNREADABLE);
  });

  test('shows the message of an API error', async ({ page }) => {
    await openCockpit(page, { status: 404, json: { code: 'initiative.not-found', message: 'No such Initiative.' } });

    await expect(alert(page)).toHaveText('No such Initiative.');
  });

  test('reports an error answer that has no JSON body', async ({ page }) => {
    await openCockpit(page, { status: 429, body: '' });

    await expect(alert(page)).toContainText('could not complete this request (HTTP 429)');
  });
});
