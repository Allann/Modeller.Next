import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import type { ChildProcess } from 'node:child_process';
import { test } from 'node:test';
import { describeServerExit, ServerLifecycle, type ServerExitChoice } from '../../electron/server-lifecycle';
import { buildServerEnv, resolveServerPort } from '../../electron/server-supervisor';

class FakeServer extends EventEmitter {
  readonly stderr = new EventEmitter();
  constructor(readonly pid: number) { super(); }

  exit(code: number, errorOutput = '') {
    this.emit('exit', code, null);
    // Real stderr can arrive after 'exit'; 'close' marks its end.
    if (errorOutput) this.stderr.emit('data', Buffer.from(errorOutput));
    this.emit('close', code, null);
  }
}

// `choices` answers each dialog in turn; `readiness` answers each start in turn (default: ready).
function createHost({ choices = [], readiness = [] }: { choices?: ServerExitChoice[]; readiness?: (() => Promise<void>)[] } = {}) {
  const servers: FakeServer[] = [];
  const spawnedWorkspaces: (string | undefined)[] = [];
  const killed: number[] = [];
  const dialogs: string[] = [];
  const counts = { restarted: 0, quit: 0 };
  const lifecycle = new ServerLifecycle({
    spawn: (activeWorkspace) => {
      const server = new FakeServer(1000 + servers.length);
      servers.push(server);
      spawnedWorkspaces.push(activeWorkspace);
      return server as unknown as ChildProcess;
    },
    waitUntilReady: () => (readiness.shift() ?? (() => Promise.resolve()))(),
    kill: (pid) => { killed.push(pid); },
    askRestartOrClose: async (diagnostic) => {
      dialogs.push(diagnostic);
      const choice = choices.shift();
      assert.ok(choice, `Unexpected dialog: ${diagnostic}`);
      return choice;
    },
    onRestarted: () => { counts.restarted += 1; },
    quit: () => { counts.quit += 1; },
  });
  return { lifecycle, servers, spawnedWorkspaces, killed, dialogs, counts };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 20));
const never = () => new Promise<void>(() => {});

for (const code of [0, 1]) {
  test(`exit code ${code} while Studio is open offers Restart, which reopens the active workspace`, async () => {
    const host = createHost({ choices: ['restart'] });
    await host.lifecycle.start();
    host.lifecycle.activeWorkspace = 'C:\\models\\orders';

    host.servers[0].exit(code, 'out of memory');
    await settle();

    assert.deepEqual(host.dialogs, [`The server exited with code ${code}.\n\nout of memory`]);
    assert.deepEqual(host.spawnedWorkspaces, [undefined, 'C:\\models\\orders']);
    assert.deepEqual(host.counts, { restarted: 1, quit: 0 });
  });
}

test('Close quits Studio without starting another server', async () => {
  const host = createHost({ choices: ['close'] });
  await host.lifecycle.start();

  host.servers[0].exit(1);
  await settle();

  assert.equal(host.servers.length, 1);
  assert.deepEqual(host.counts, { restarted: 0, quit: 1 });
});

test('a restart that fails asks again instead of retrying on its own', async () => {
  const host = createHost({
    choices: ['restart', 'close'],
    readiness: [() => Promise.resolve(), () => Promise.reject(new Error('not ready in time'))],
  });
  await host.lifecycle.start();

  host.servers[0].exit(1);
  await settle();

  assert.deepEqual(host.dialogs, ['The server exited with code 1.', 'not ready in time']);
  assert.deepEqual(host.killed, [1001]);
  assert.deepEqual(host.counts, { restarted: 0, quit: 1 });
});

test('a restarted server that exits again is handled the same way', async () => {
  const host = createHost({ choices: ['restart', 'restart'] });
  await host.lifecycle.start();

  host.servers[0].exit(1);
  await settle();
  host.servers[1].exit(1);
  await settle();

  assert.equal(host.servers.length, 3);
  assert.equal(host.counts.restarted, 2);
});

test('an exit during the first start rejects at once and shows no Restart dialog', async () => {
  const host = createHost({ readiness: [never] });

  const starting = host.lifecycle.start();
  host.servers[0].exit(1, 'EADDRINUSE');

  await assert.rejects(starting, /exited with code 1\.\n\nEADDRINUSE/);
  await settle();
  assert.deepEqual(host.dialogs, []);
});

test('a server process that cannot be started rejects with the reason', async () => {
  const host = createHost({ readiness: [never] });

  const starting = host.lifecycle.start();
  host.servers[0].emit('error', new Error('spawn ENOENT'));

  await assert.rejects(starting, /spawn ENOENT/);
});

test('stopping on purpose kills the server and shows no dialog', async () => {
  const host = createHost();
  await host.lifecycle.start();

  host.lifecycle.stop();
  host.servers[0].exit(1);
  await settle();

  assert.deepEqual(host.killed, [1000]);
  assert.deepEqual(host.dialogs, []);
});

test('stopping during a restart ends the restart', async () => {
  const host = createHost({ choices: ['restart'], readiness: [() => Promise.resolve(), never] });
  await host.lifecycle.start();
  host.servers[0].exit(1);
  await settle();

  host.lifecycle.stop();
  host.servers[1].exit(1);
  await settle();

  assert.deepEqual(host.killed, [1001]);
  assert.equal(host.dialogs.length, 1);
  assert.deepEqual(host.counts, { restarted: 0, quit: 0 });
});

test('a server that already exited is not killed again on quit', async () => {
  const host = createHost({ choices: ['close'] });
  await host.lifecycle.start();
  host.servers[0].exit(1);
  await settle();

  host.lifecycle.stop();

  assert.deepEqual(host.killed, []);
});

test('the exit description names a signal and keeps only the end of long output', () => {
  assert.equal(describeServerExit(null, 'SIGKILL', ''), 'The server was stopped by signal SIGKILL.');

  const description = describeServerExit(1, null, `${'x'.repeat(5000)}the reason`);

  assert.ok(description.length < 1100);
  assert.ok(description.endsWith('the reason'));
});

test('the active workspace wins over the operator setting, which wins over the recent one', () => {
  const original = process.env.MODELLER_STUDIO_WORKSPACE;
  process.env.MODELLER_STUDIO_WORKSPACE = 'operator';
  try {
    assert.equal(buildServerEnv(3100, 'recent').MODELLER_STUDIO_WORKSPACE, 'operator');
    assert.equal(buildServerEnv(3100, 'recent', 'active').MODELLER_STUDIO_WORKSPACE, 'active');
  } finally {
    if (original === undefined) delete process.env.MODELLER_STUDIO_WORKSPACE;
    else process.env.MODELLER_STUDIO_WORKSPACE = original;
  }
});

test('the server port is 3100 unless MODELLER_STUDIO_PORT names another', () => {
  assert.equal(resolveServerPort({}), 3100);
  assert.equal(resolveServerPort({ MODELLER_STUDIO_PORT: '3177' }), 3177);
});
