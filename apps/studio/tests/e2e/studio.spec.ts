import { mkdtemp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { expect, test, type Page } from '@playwright/test';

async function createStandaloneWorkspace(): Promise<{ root: string; documentPath: string }> {
  const root = await mkdtemp(path.join(tmpdir(), 'modeller-studio-workspace-'));
  await mkdir(path.join(root, '.modeller'), { recursive: true });
  await mkdir(path.join(root, 'model'), { recursive: true });
  await writeFile(
    path.join(root, '.modeller', 'config.json'),
    JSON.stringify({ version: '1.0', sources: ['model/context.modeller'] }, null, 2),
  );
  const documentPath = path.join(root, 'model', 'context.modeller');
  await writeFile(documentPath, 'rml 1.0\ncontext Standalone Workspace\n  version 1.0.0\nend\n');
  return { root, documentPath };
}

// Studio's CLI child processes run with the workspace as their working directory, and Windows
// refuses to delete a directory while one is still exiting — so retry instead of failing the test.
async function removeWorkspace(root: string): Promise<void> {
  await rm(root, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}

async function openStandaloneDocument(page: Page, root: string): Promise<void> {
  // samples/child-care also has a context.modeller, so wait for its own files to appear and then
  // go away; otherwise the click below can open the sample's document instead.
  const sampleDocument = page.getByText('booking.modeller', { exact: true });
  await page.goto('/');
  await expect(sampleDocument).toBeVisible();
  await page.getByLabel('Workspace directory path').fill(root);
  await page.getByLabel('Workspace directory path').press('Enter');
  await expect(sampleDocument).not.toBeVisible();

  await page.getByText('context.modeller', { exact: true }).click();
  await expect(page.locator('.view-lines')).toContainText('Standalone Workspace', { timeout: 15_000 });
}

test('studio loads, lists sample documents, opens one in Monaco', async ({ page }) => {
  await page.goto('/');

  await expect(page.getByText('booking.modeller', { exact: true })).toBeVisible();

  await page.getByText('booking.modeller', { exact: true }).click();
  const editor = page.locator('.editor-container .monaco-editor');
  await expect(editor).toBeVisible();
  await expect(page.locator('.view-lines')).toContainText('entity Booking');
});

test('the editor explains a keyword, marks an error at its line, and inserts quoted references', async ({ page }) => {
  const { root, documentPath } = await createStandaloneWorkspace();
  try {
    await writeFile(documentPath, 'rml 1.0\ncontext Standalone Workspace\n  version 1.0.0\nend\nentity Order\n  field Total\n    type banana\n  end\nend\n');
    await openStandaloneDocument(page, root);

    await page.locator('.view-line').getByText('entity', { exact: true }).first().hover();
    const hover = page.locator('.monaco-hover:visible');
    await expect(hover).toContainText('Describe a thing that the business tracks one by one.', { timeout: 15_000 });
    await expect(hover).not.toContainText('"kind"');

    const marker = page.locator('.squiggly-error').first();
    await expect(marker).toBeVisible();
    const lineOf = async (text: string) => (await page.locator('.view-line').filter({ hasText: text }).first().boundingBox())!.y;
    expect(Math.abs((await marker.boundingBox())!.y - (await lineOf('type banana')))).toBeLessThan(10);

    await page.locator('.view-line').filter({ hasText: 'type banana' }).click();
    await page.keyboard.press('Control+End');
    await page.keyboard.type('behaviour Place order\n');
    await page.keyboard.type('for ');
    await page.locator('.suggest-widget').getByText('Order', { exact: true }).first().click();
    await expect(page.locator('.view-lines')).toContainText('for "Order"');
  } finally {
    await removeWorkspace(root);
  }
});

test('opening a single package document does not show a false context-declaration diagnostic', async ({ page }) => {
  // Regression test for issue #59/#116: booking.modeller declares no context of its own (only
  // context.modeller does), and used to show a false "context declaration required" diagnostic
  // because Modeller.LanguageServer only knew about whichever document had been explicitly
  // didOpen'd. Opening booking.modeller alone, without ever opening context.modeller, now relies
  // on the server loading sibling sources from .modeller/config.json itself.
  await page.goto('/');

  await page.getByText('booking.modeller', { exact: true }).click();
  const editor = page.locator('.editor-container .monaco-editor');
  await expect(editor).toBeVisible();
  await expect(page.locator('.view-lines')).toContainText('entity Booking');

  // Give the LSP round trip (didOpen -> publishDiagnostics) a beat to land.
  await page.waitForTimeout(600);
  await expect(page.locator('.squiggly-error')).toHaveCount(0);
});

// The active workspace is a single, server-wide value (see src/server/workspace.ts) rather than
// per-request, so any test that switches it must switch it back — otherwise a later test (in this
// run or the next) starts from whichever workspace the previous switching test left behind.
test.afterEach(async ({ request }) => {
  await request.post('/api/workspace', { data: { path: '../../samples/child-care' } });
});

test('loads a different local workspace directory without restarting', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByText('booking.modeller', { exact: true })).toBeVisible();

  await page.getByLabel('Workspace directory path').fill('../../samples/ordering');
  await page.getByLabel('Workspace directory path').press('Enter');

  await expect(page.getByText('order.modeller', { exact: true })).toBeVisible();
  await expect(page.getByText('booking.modeller', { exact: true })).not.toBeVisible();
});

test('checks documents against the newly loaded workspace, not the one Studio started with', async ({ page }) => {
  // Arrange: the server starts on samples/child-care, then switches to a different workspace.
  await page.goto('/');
  await page.getByLabel('Workspace directory path').fill('../../samples/ordering');
  await page.getByLabel('Workspace directory path').press('Enter');
  await expect(page.getByText('order.modeller', { exact: true })).toBeVisible();
  const diagnosticsPublished = page.waitForEvent('websocket').then((socket) =>
    socket.waitForEvent('framereceived', (frame) => frame.payload.toString().includes('publishDiagnostics')));

  // Act
  await page.getByText('order.modeller', { exact: true }).click();
  const diagnosticsFrame = await diagnosticsPublished;

  // Assert: sibling sources came from samples/ordering, so its references resolve.
  expect(diagnosticsFrame.payload.toString()).toContain('"diagnostics":[]');
  await expect(page.locator('.squiggly-error')).toHaveCount(0);
});

test('reports an error and keeps the previous workspace when the directory has no workspace configuration', async ({ page }) => {
  const notAWorkspace = await mkdtemp(path.join(tmpdir(), 'modeller-studio-empty-'));
  try {
    await page.goto('/');
    await expect(page.getByText('booking.modeller', { exact: true })).toBeVisible();

    await page.getByLabel('Workspace directory path').fill(notAWorkspace);
    await page.getByLabel('Workspace directory path').press('Enter');

    await expect(page.locator('.status-bar-error')).toContainText("isn't a recognised Modeller workspace");
    await expect(page.getByText('booking.modeller', { exact: true })).toBeVisible();
  } finally {
    await rm(notAWorkspace, { recursive: true, force: true });
  }
});

test('loads a workspace directory outside samples/, and edits reach disk only once the debounced save fires', async ({ page }) => {
  const { root: workspaceRoot, documentPath } = await createStandaloneWorkspace();
  try {
    await openStandaloneDocument(page, workspaceRoot);
    const editor = page.locator('.editor-container .monaco-editor');

    const savePut = page.waitForResponse(
      (response) => response.url().includes('/api/document') && response.request().method() === 'PUT',
    );

    await editor.click();
    await page.keyboard.press('End');
    await page.keyboard.type(' edited');

    // Immediately after typing, the edit lives only in the browser session — the debounced save
    // (WorkbenchShell's onDocumentChange) hasn't fired yet (it waits 500ms after the last keystroke).
    const onDiskBeforeSave = await readFile(documentPath, 'utf-8');
    expect(onDiskBeforeSave).not.toContain('edited');

    // Once the debounce elapses and the save request completes, the edit reaches disk.
    await savePut;
    const onDiskAfterSave = await readFile(documentPath, 'utf-8');
    expect(onDiskAfterSave).toContain('edited');
  } finally {
    await removeWorkspace(workspaceRoot);
  }
});

test('saves an edit typed before the language server has connected', async ({ page }) => {
  // Arrange: accept the language server socket but never answer on it.
  await page.routeWebSocket('**/lsp', () => {});
  const { root: workspaceRoot, documentPath } = await createStandaloneWorkspace();
  try {
    await openStandaloneDocument(page, workspaceRoot);

    // Act
    await page.locator('.editor-container .monaco-editor').click();
    await page.keyboard.press('End');
    await page.keyboard.type(' edited');

    // Assert
    await expect.poll(() => readFile(documentPath, 'utf-8')).toContain('edited');
  } finally {
    await removeWorkspace(workspaceRoot);
  }
});
