// The preload bridge (preload.ts) attaches to every page that a window loads, not only the first
// one. These guards keep each window on Studio's own server, so no other page can get the bridge.
// See finding 2 in docs/security/electron-threat-model.md and issue #151.
import type { WebContents } from 'electron';

export function isStudioUrl(url: string, port: number): boolean {
  try {
    return new URL(url).origin === `http://localhost:${port}`;
  } catch {
    return false;
  }
}

export function restrictNavigation(webContents: WebContents, port: number): void {
  const blockForeignNavigation = (event: { preventDefault(): void; url: string }) => {
    if (!isStudioUrl(event.url, port)) event.preventDefault();
  };
  webContents.on('will-navigate', blockForeignNavigation);
  // A redirect from Studio's own server does not raise 'will-navigate' for its target.
  webContents.on('will-redirect', blockForeignNavigation);
  webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
}
