// Electron shell around the existing local Studio server (see server.ts) — a thin supervisor and
// window, not a rewrite. See server-supervisor.ts for the server-process lifecycle helpers, menu.ts
// for the File menu, and panel-windows.ts for the detachable Diagram/Generation tool windows this
// file orchestrates.
//
// Replaces the previous browser-launch installer's real bug: ModellerStudio.vbs ran the server
// with a hidden window (shell.Run(..., 0, False)) — there was no visible window, taskbar entry, or
// way to quit other than Task Manager. A BrowserWindow here has a real close button, and
// before-quit tears down the spawned server (and, transitively, the LSP dotnet subprocess it owns).
import { app, BrowserWindow, Menu, dialog, ipcMain, type NativeImage } from 'electron';
import path from 'node:path';
import {
  killServerTree,
  resolveForwardedArgs,
  resolveSecondInstanceWorkspacePath,
  resolveServerPort,
  spawnServer,
  waitForServerReady,
} from './server-supervisor';
import { ServerLifecycle, type ServerExitChoice } from './server-lifecycle';
import { fetchWorkspaceInfo } from './workspace-client';
import { buildApplicationMenu, openFolder, openGeneratedSolution, pushWorkspaceRoot, refreshApplicationMenu, revealGeneratedOutput } from './menu';
import { closeAllPanelWindows, detachState, isPanelKind, openPanelWindow } from './panel-windows';
import { restrictNavigation } from './navigation-guard';
import { fetchAppIcon } from './app-icon';
import { addRecentWorkspace, loadRecentWorkspaces } from './recent-workspaces';

const SERVER_PORT = resolveServerPort(process.env);

let server: ServerLifecycle | undefined;
let mainWindow: BrowserWindow | undefined;
// False while the window has no Studio page, only a blank or connection-error one (see trackStudioPage).
let isStudioPageOpen = false;
let appIcon: NativeImage | undefined;

function broadcastPanelDetachState(): void {
  // A detached panel is parented to mainWindow, so closing mainWindow closes it too (see
  // panel-windows.ts) — its own 'closed' handler calls back into here as part of that same
  // teardown, by which point mainWindow's webContents may already be destroyed even though the
  // mainWindow reference itself isn't nulled out until mainWindow's own 'closed' handler runs.
  if (!mainWindow || mainWindow.isDestroyed() || mainWindow.webContents.isDestroyed()) return;
  mainWindow.webContents.send('panel:detach-state', detachState());
}

async function askRestartOrClose(diagnostic: string): Promise<ServerExitChoice> {
  const options: Electron.MessageBoxOptions = {
    type: 'error',
    title: 'Modeller Studio',
    message: 'The local server stopped',
    detail: `Studio cannot save, check or generate without it.\n\nRestart keeps your open documents and saves your latest edits. Close ends Studio, and edits that are not saved are lost.\n\n${diagnostic}`,
    buttons: ['Restart', 'Close'],
    defaultId: 0,
    // Escape must not discard unsaved edits, so it is the same as Restart.
    cancelId: 0,
    noLink: true,
  };
  const { response } = mainWindow ? await dialog.showMessageBox(mainWindow, options) : await dialog.showMessageBox(options);
  return response === 1 ? 'close' : 'restart';
}

// Chromium's code for a load that was interrupted by another one, which leaves the open page alone.
const ERR_ABORTED = -3;

function trackStudioPage(window: BrowserWindow): void {
  window.webContents.on('did-navigate', () => { isStudioPageOpen = true; });
  window.webContents.on('did-fail-load', (_event, errorCode, _description, _url, isMainFrame) => {
    if (isMainFrame && errorCode !== ERR_ABORTED) isStudioPageOpen = false;
  });
}

async function loadStudioPage(window: BrowserWindow): Promise<void> {
  try {
    await window.loadURL(`http://localhost:${SERVER_PORT}`);
  } catch (error) {
    // Expected if the server exits during the load: the Restart dialog follows, then a new load.
    console.error(error);
  }
}

// Never reloads a page that is already open: it holds edits the stopped server could not save.
function resumeAfterServerRestart(): void {
  if (!mainWindow) return;
  if (isStudioPageOpen) mainWindow.webContents.send('server:restarted');
  else void loadStudioPage(mainWindow);
}

const gotSingleInstanceLock = app.requestSingleInstanceLock();
if (!gotSingleInstanceLock) {
  // Another instance is already running (e.g. a second `.modeller-workspace` file was
  // double-clicked) — today's server binds a fixed port per workspace root, so a second instance
  // can't usefully run alongside the first. Focus the existing window instead.
  app.quit();
} else {
  app.on('second-instance', (_event, argv) => {
    if (!mainWindow) return;
    if (mainWindow.isMinimized()) mainWindow.restore();
    mainWindow.focus();

    // A second `.modeller-workspace` double-click carries its target as a command-line argument
    // (see resolveSecondInstanceWorkspacePath) — route it into the already-running window the same
    // way File > Open Folder does, rather than just focusing an unchanged workspace. `argv` is the
    // second instance's own argv, shaped the same as this instance's (both launched the same way,
    // dev or packaged), so `process.defaultApp` still tells us which shape to expect.
    const workspacePath = resolveSecondInstanceWorkspacePath(argv, process.defaultApp);
    if (workspacePath) pushWorkspaceRoot(mainWindow, workspacePath);
  });

  ipcMain.on('panel:detach', (_event, kind: unknown) => {
    if (!mainWindow || !isPanelKind(kind)) return;
    openPanelWindow(kind, SERVER_PORT, mainWindow, appIcon, broadcastPanelDetachState);
    broadcastPanelDetachState();
  });

  // Triggered by clicking the folder name in the renderer's status bar (StatusBar.tsx) — reuses
  // the exact same dialog + push behavior as the File menu's own "Open Folder..." item.
  ipcMain.on('dialog:open-folder-request', () => {
    if (mainWindow) void openFolder(mainWindow);
  });

  ipcMain.on('generated-code:open-output', () => {
    if (mainWindow) void revealGeneratedOutput(mainWindow, SERVER_PORT);
  });

  ipcMain.on('generated-code:open-solution', () => {
    if (mainWindow) void openGeneratedSolution(mainWindow, SERVER_PORT);
  });

  // Sent by WorkbenchShell's onLoadWorkspace only after a workspace actually finishes loading
  // (not merely picked in the dialog) — see recent-workspaces.ts. Rebuilds the menu so File > Open
  // Recent reflects it immediately, since Electron menus don't live-update their submenus.
  ipcMain.on('workspace:record-recent', (_event, root: string) => {
    if (server) server.activeWorkspace = root;
    addRecentWorkspace(root);
    if (mainWindow) refreshApplicationMenu(mainWindow, SERVER_PORT);
  });

  // WorkbenchShell's detachedPanels React state resets to "nothing detached" on every page load,
  // including Window > Reload/Force Reload — openPanels in panel-windows.ts is unaffected by the
  // main window reloading, so without this a reload would make WorkbenchShell re-dock panels that
  // are still genuinely open in their own windows. Pulled by the renderer on mount (rather than
  // pushed from did-finish-load) because a push can race a fresh page load and arrive before
  // WorkbenchShell's onPanelDetachState listener is attached, in which case it's simply missed.
  ipcMain.on('panel:detach-state-request', broadcastPanelDetachState);

  app.whenReady().then(async () => {
    // electron-dist/main.js's parent directory is the app root in both dev (apps/studio, `electron
    // .`) and packaged (resources/app, asar disabled) layouts — see electron-builder.json.
    const resourcesPath = path.resolve(__dirname, '..');
    const forwardedArgs = resolveForwardedArgs(process.argv, process.defaultApp);

    // Falls back to the most recently opened folder (see recent-workspaces.ts) so a restart resumes
    // where you left off rather than always landing on the bundled sample workspace — but only when
    // nothing more specific already names one: a `.modeller-workspace` file association in
    // forwardedArgs is resolved inside the spawned server itself (workspace-package.ts) and already
    // takes priority over this env-var fallback regardless, so passing it here never fights that.
    server = new ServerLifecycle({
      spawn: (activeWorkspace) => {
        const child = spawnServer(resourcesPath, forwardedArgs, SERVER_PORT, loadRecentWorkspaces()[0], activeWorkspace);
        child.stderr?.on('data', (chunk: Buffer) => console.error(`[server] ${chunk.toString('utf-8')}`));
        child.on('exit', (code) => console.log(`[server] exited with code ${code}`));
        return child;
      },
      waitUntilReady: () => waitForServerReady(SERVER_PORT),
      kill: killServerTree,
      askRestartOrClose,
      onRestarted: resumeAfterServerRestart,
      quit: () => app.quit(),
    });

    try {
      await server.start();
    } catch (error) {
      console.error(error);
      // Loading the window against a server that never came up would just show Chromium's own
      // connection-error page — an unhelpful, unbranded dead end. Fail loudly and stop instead.
      dialog.showErrorBox(
        'Modeller Studio failed to start',
        `The local server did not become ready.\n\n${error instanceof Error ? error.message : String(error)}`,
      );
      app.quit();
      return;
    }
    server.activeWorkspace = (await fetchWorkspaceInfo(SERVER_PORT))?.root;
    appIcon = await fetchAppIcon(SERVER_PORT);

    mainWindow = new BrowserWindow({
      width: 1440,
      height: 900,
      title: 'Modeller Studio',
      icon: appIcon,
      webPreferences: {
        nodeIntegration: false,
        contextIsolation: true,
        preload: path.join(__dirname, 'preload.js'),
      },
    });
    restrictNavigation(mainWindow.webContents, SERVER_PORT);
    trackStudioPage(mainWindow);
    mainWindow.on('closed', () => { mainWindow = undefined; });
    Menu.setApplicationMenu(buildApplicationMenu(mainWindow, SERVER_PORT));
    await loadStudioPage(mainWindow);
  });

  app.on('window-all-closed', () => app.quit());
  app.on('before-quit', () => {
    closeAllPanelWindows();
    server?.stop();
  });
}
