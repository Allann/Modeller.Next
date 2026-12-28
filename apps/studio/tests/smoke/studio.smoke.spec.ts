import { once } from 'node:events';
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import path from 'node:path';
import { expect, type Page } from '@playwright/test';
import { findFreePort, test, type StudioApp } from './studio-app';

const document = (page: Page, name: string) => page.getByText(name, { exact: true });

// Collects what a failed start shows, and resolves once the app has ended by itself.
async function waitForFailedStart(app: StudioApp): Promise<{ exitCode: number | null; output: string }> {
  const process = app.electron.process();
  let output = '';
  process.stdout?.on('data', (chunk: Buffer) => { output += chunk.toString('utf-8'); });
  if (process.exitCode === null) await once(process, 'exit');
  return { exitCode: process.exitCode, output };
}

test('first launch shows a responsive window with no errors', async ({ studio }) => {
  await studio.openSampleAtLaunch('child-care');

  const app = await studio.launch();
  const page = await app.electron.firstWindow();
  const errors: string[] = [];
  page.on('pageerror', (error) => errors.push(error.message));
  page.on('console', (message) => { if (message.type() === 'error') errors.push(message.text()); });
  await document(page, 'booking.modeller').click();

  await expect(page.locator('.view-lines')).toContainText('entity Booking');
  expect(await app.electron.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows().map((window) => window.isVisible()))).toEqual([true]);
  expect(await app.dialogs()).toEqual([]);
  expect(errors).toEqual([]);
});

test('a server that cannot start shows the failure and ends Studio', async ({ studio }) => {
  const invalidPort = 70_000;

  const app = await studio.launch(invalidPort);
  const { exitCode, output } = await waitForFailedStart(app);

  expect(output).toContain('Modeller Studio failed to start');
  expect(exitCode).toBe(0);
});

test('a port that another program uses shows the reason and ends Studio', async ({ studio }) => {
  const port = await findFreePort();
  const otherProgram = createServer((_request, response) => response.end('not Studio')).listen(port, 'localhost');
  await once(otherProgram, 'listening');

  const app = await studio.launch(port);
  const { exitCode, output } = await waitForFailedStart(app);
  otherProgram.close();

  expect(output).toContain('Modeller Studio failed to start');
  expect(output).toContain('address already in use');
  expect(exitCode).toBe(0);
});

test('Restart after a server crash saves the edits typed while it was down', async ({ studio }) => {
  const root = await studio.openSampleAtLaunch('child-care');
  const app = await studio.launch();
  const page = await app.electron.firstWindow();
  await document(page, 'context.modeller').click();
  await expect(page.locator('.view-lines')).toContainText('context');

  app.killServer();
  await expect.poll(async () => (await app.dialogs()).length).toBe(1);
  await page.locator('.editor-container .monaco-editor').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('\n# typed while down');
  await app.selectInLatestDialog('Restart');

  await expect.poll(() => readFile(path.join(root, 'model', 'context.modeller'), 'utf-8')).toContain('# typed while down');
  await expect(page.locator('.view-lines')).toContainText('typed while down');
  expect(await app.workspaceRoot(page)).toBe(root);
});

test('Restart shows the document again when the server crashed before the editor had connected', async ({ studio }) => {
  const root = await studio.openSampleAtLaunch('child-care');
  const app = await studio.launch();
  const page = await app.electron.firstWindow();
  let breakFirstConnection: (() => Promise<void>) | undefined;
  await page.routeWebSocket('**/lsp', (socket) => {
    // The first connection opens but never answers, as if the language server is still starting.
    if (breakFirstConnection) socket.connectToServer();
    else breakFirstConnection = () => socket.close();
  });
  // The route applies only to pages that load after it is set.
  await page.reload();
  await document(page, 'context.modeller').click();
  await expect(page.locator('.view-lines')).toContainText('context');
  await expect.poll(() => breakFirstConnection).toBeDefined();

  app.killServer();
  await breakFirstConnection!();
  await expect.poll(async () => (await app.dialogs()).length).toBe(1);
  await page.locator('.editor-container .monaco-editor').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('\n# typed while down');
  await app.selectInLatestDialog('Restart');

  await expect.poll(() => readFile(path.join(root, 'model', 'context.modeller'), 'utf-8')).toContain('# typed while down');
  await expect(page.locator('.view-lines')).toContainText('typed while down');
});

test('Close after a server crash ends Studio', async ({ studio }) => {
  await studio.openSampleAtLaunch('child-care');
  const app = await studio.launch();
  await expect(document(await app.electron.firstWindow(), 'context.modeller')).toBeVisible();
  const process = app.electron.process();

  app.killServer();
  await expect.poll(async () => (await app.dialogs()).at(-1)?.buttons).toEqual(['Restart', 'Close']);
  // The app can end before it confirms the selection.
  await app.selectInLatestDialog('Close').catch(() => {});

  await expect.poll(() => process.exitCode).toBe(0);
});

test('opening a workspace package while Studio runs switches the open window', async ({ studio }) => {
  await studio.openSampleAtLaunch('child-care');
  const app = await studio.launch();
  const page = await app.electron.firstWindow();
  await expect(document(page, 'context.modeller')).toBeVisible();

  const secondInstance = studio.launchSecondInstance(app.port, await studio.createWorkspacePackage());

  await expect(document(page, 'packaged-context.modeller')).toBeVisible();
  await expect(document(page, 'context.modeller')).toHaveCount(0);
  await expect.poll(() => secondInstance.exitCode).toBe(0);
  expect(app.electron.windows()).toHaveLength(1);
});

test('a detached panel opens where it was before Studio was closed', async ({ studio }) => {
  await studio.openSampleAtLaunch('child-care');
  const bounds = { x: 120, y: 90, width: 640, height: 480 };
  const panelBounds = (app: StudioApp) => app.electron.evaluate(({ BrowserWindow }) =>
    BrowserWindow.getAllWindows().find((window) => window.webContents.getURL().includes('/panels/diagram'))?.getBounds());
  const detachDiagram = async (app: StudioApp) => {
    const page = await app.electron.firstWindow();
    const panelOpened = app.electron.waitForEvent('window');
    await page.getByTitle('Open in a separate window').first().click();
    await (await panelOpened).waitForURL('**/panels/diagram');
  };
  const firstRun = await studio.launch();
  await detachDiagram(firstRun);
  await firstRun.electron.evaluate(({ BrowserWindow }, newBounds) => {
    BrowserWindow.getAllWindows().find((window) => window.webContents.getURL().includes('/panels/diagram'))!.setBounds(newBounds);
  }, bounds);
  await expect.poll(() => studio.readUserData('panel-window-state.json')).toContain('"width": 640');
  await firstRun.electron.close();

  const secondRun = await studio.launch();
  await detachDiagram(secondRun);

  expect(await panelBounds(secondRun)).toEqual(bounds);
});
