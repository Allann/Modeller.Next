// Electron-independent helpers for electron/main.ts, kept in their own module (no `import
// 'electron'`) so they can be unit-tested under plain Node — requiring the real `electron` package
// outside an actual Electron process returns a path string, not the {app, BrowserWindow, ...} API,
// so main.ts itself can't be imported directly from a Node test.
import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import path from 'node:path';

export function resolveForwardedArgs(argv: readonly string[], defaultApp: boolean): string[] {
  // Dev (`electron .`): argv is [electronExe, mainJsPath, ...userArgs] — same shape tsx/dist/cli.mjs
  // itself would see. Packaged: argv is [appExe, ...userArgs] — no separate "script" entry, since
  // the packaged binary *is* the entry point. `process.defaultApp` is Electron's own signal for
  // which shape applies (true only when running unpackaged via `electron .`/`electron <path>`).
  return defaultApp ? argv.slice(2) : argv.slice(1);
}

const WORKSPACE_PACKAGE_EXTENSION = '.modeller-workspace';

// Mirrors src/server/workspace-package.ts's resolveWorkspacePackageArgument, duplicated here
// (rather than imported) because electron/tsconfig.json's rootDir is scoped to this folder and
// excludes src/ — see menu.ts's folderName for the same pattern. Used by main.ts's
// second-instance handler to find the workspace path a second double-clicked file association
// carries, so it can be routed into the already-running window instead of being silently dropped.
export function resolveSecondInstanceWorkspacePath(argv: readonly string[], defaultApp: boolean): string | undefined {
  const forwarded = resolveForwardedArgs(argv, defaultApp);
  const direct = forwarded.find((arg) => arg.toLowerCase().endsWith(WORKSPACE_PACKAGE_EXTENSION));
  if (direct) return direct;
  const openIndex = forwarded.findIndex((arg) => arg === '--open-workspace-package');
  return openIndex >= 0 ? forwarded[openIndex + 1] : undefined;
}

const DEFAULT_SERVER_PORT = 3100;

// MODELLER_STUDIO_PORT lets a second copy of Studio, such as the one the smoke tests start
// (tests/smoke), run beside an installed Studio that already uses the default port.
export function resolveServerPort(env: NodeJS.ProcessEnv): number {
  return env.MODELLER_STUDIO_PORT ? Number(env.MODELLER_STUDIO_PORT) : DEFAULT_SERVER_PORT;
}

// The env var src/server/workspace.ts's resolveWorkspaceRoot() falls back to (after an explicit
// `current` workspace and before the hardcoded samples/child-care default) when nothing else names
// a workspace — see buildServerEnv's `initialWorkspace` for how main.ts feeds Studio's own
// most-recently-opened folder into it, so a restart resumes where you left off instead of always
// landing back on the sample.
const INITIAL_WORKSPACE_ENV_VAR = 'MODELLER_STUDIO_WORKSPACE';

// Isolated from spawnServer below purely so this decision is unit-testable without mocking
// child_process.spawn — see tests/unit/windows-open.test.ts.
//
// `activeWorkspace` is for a server restarted while Studio is open (see server-lifecycle.ts): it is
// the workspace the window already shows, so it wins over everything, the operator's value included.
export function buildServerEnv(port: number, initialWorkspace?: string, activeWorkspace?: string): NodeJS.ProcessEnv {
  return {
    // initialWorkspace is spread in *before* `...process.env`, i.e. it only ever fills a gap — an
    // operator-set MODELLER_STUDIO_WORKSPACE already present in Electron's own environment always
    // wins over "whatever was last opened in the UI".
    ...(initialWorkspace ? { [INITIAL_WORKSPACE_ENV_VAR]: initialWorkspace } : {}),
    ...process.env,
    ...(activeWorkspace ? { [INITIAL_WORKSPACE_ENV_VAR]: activeWorkspace } : {}),
    ELECTRON_RUN_AS_NODE: '1',
    PORT: String(port),
    // Matches the previous .cmd installer's own `set "NODE_ENV=production"` — the Electron shell
    // always runs against a built .next output (npm run build), never Next's dev server, so
    // server.ts's own `dev = process.env.NODE_ENV !== 'production'` must resolve false here
    // regardless of what NODE_ENV happens to be set to in Electron's own environment.
    NODE_ENV: 'production',
  };
}

/**
 * Spawns the packaged app's pre-bundled server (server-dist/server.js, built by
 * scripts/bundle-server.mjs from server.ts) as a genuine child Node process via
 * ELECTRON_RUN_AS_NODE — a plain compiled-JS entry point, not raw TypeScript run through a
 * runtime transpiler, so the packaged app doesn't need to ship its own source or a dev tool (tsx)
 * to interpret it. The child's process.argv shape matches a plain `node server-dist/server.js
 * <args>` invocation exactly — workspace-package.ts's resolveWorkspacePackageArgument()
 * (process.argv.slice(2)) needs no changes for the file-association open-with path to keep working.
 *
 * With an `activeWorkspace`, `forwardedArgs` are left out: a `.modeller-workspace` among them would
 * take priority inside the server and switch it back to the workspace Studio was launched with.
 */
export function spawnServer(
  resourcesPath: string,
  forwardedArgs: readonly string[],
  port: number,
  initialWorkspace?: string,
  activeWorkspace?: string,
): ChildProcess {
  const serverEntry = path.join(resourcesPath, 'server-dist', 'server.js');
  return spawn(process.execPath, [serverEntry, ...(activeWorkspace ? [] : forwardedArgs)], {
    cwd: resourcesPath,
    env: buildServerEnv(port, initialWorkspace, activeWorkspace),
    stdio: ['ignore', 'pipe', 'pipe'],
  });
}

export async function waitForServerReady(port: number, timeoutMs = 20_000, intervalMs = 200): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  let lastError: unknown;
  for (;;) {
    const remaining = deadline - Date.now();
    if (remaining <= 0) {
      throw new Error(`Modeller Studio server did not become ready on port ${port}: ${lastError instanceof Error ? lastError.message : (lastError ?? 'timed out')}`);
    }
    try {
      // Bounded by whatever's left of the overall deadline, not a fresh per-attempt timeout — a
      // request that connects but never responds must not push the total wait past timeoutMs.
      const response = await fetch(`http://localhost:${port}/api/workspace`, { signal: AbortSignal.timeout(remaining) });
      // Not response.ok — /api/workspace legitimately answers with a clean 404 before any
      // workspace is open (see workspace-error-response.ts), and that still means the server is
      // up. Readiness only needs proof this is *our* server responding with its own JSON shape,
      // not that a workspace is loaded — guards against some unrelated process already bound to
      // this port answering with an HTTP response that isn't ours.
      const data: unknown = await response.json();
      if (data && typeof data === 'object' && ('sources' in data || 'error' in data)) return;
      lastError = new Error(`Unexpected response from port ${port}.`);
    } catch (error) {
      lastError = error;
    }
    await new Promise((resolve) => setTimeout(resolve, intervalMs));
  }
}

// Plain child.kill() doesn't reliably kill Windows descendants — the server process spawns its own
// `dotnet` Modeller.LanguageServer child (see server/lsp-process.ts) that would otherwise survive
// the window closing. This is Windows-only (matches apps/studio's Windows-only dist:windows target).
export function killServerTree(pid: number): void {
  if (process.platform === 'win32') spawnSync('taskkill', ['/pid', String(pid), '/t', '/f']);
  else process.kill(pid);
}
