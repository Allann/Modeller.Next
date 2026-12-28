import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { test } from 'node:test';
import type { WebContents } from 'electron';
import { isStudioUrl, restrictNavigation } from '../../electron/navigation-guard';

const PORT = 3100;

class FakeWebContents extends EventEmitter {
  windowOpenHandler: (() => { action: string }) | undefined;
  setWindowOpenHandler(handler: () => { action: string }) { this.windowOpenHandler = handler; }
}

function guarded(): FakeWebContents {
  const webContents = new FakeWebContents();
  restrictNavigation(webContents as unknown as WebContents, PORT);
  return webContents;
}

function isBlocked(eventName: string, url: string): boolean {
  let blocked = false;
  guarded().emit(eventName, { url, preventDefault: () => { blocked = true; } });
  return blocked;
}

test("recognises only Studio's own origin", () => {
  assert.equal(isStudioUrl('http://localhost:3100/panels/diagram', PORT), true);
  for (const url of ['https://localhost:3100/', 'http://localhost:4000/', 'http://localhost:3100.evil.example/', 'http://localhost:3100@evil.example/', 'file:///C:/x.html', 'not a url']) {
    assert.equal(isStudioUrl(url, PORT), false, url);
  }
});

for (const eventName of ['will-navigate', 'will-redirect']) {
  test(`${eventName} blocks another origin and permits Studio's own routes`, () => {
    assert.equal(isBlocked(eventName, 'https://evil.example/'), true);
    assert.equal(isBlocked(eventName, 'http://localhost:3100/panels/generation'), false);
  });
}

test('denies every new window', () => {
  assert.deepEqual(guarded().windowOpenHandler?.(), { action: 'deny' });
});
