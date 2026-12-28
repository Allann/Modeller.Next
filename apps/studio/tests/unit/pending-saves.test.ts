import assert from 'node:assert/strict';
import { test } from 'node:test';
import { PendingSaves } from '../../src/lib/pendingSaves';

test('saving the latest content settles the edit', () => {
  const pending = new PendingSaves();
  pending.record('a.modeller', 'first');

  pending.confirm('a.modeller', 'first');

  assert.deepEqual(pending.entries(), []);
});

test('an edit made while an older one was being saved is still pending', () => {
  const pending = new PendingSaves();
  pending.record('a.modeller', 'first');
  pending.record('a.modeller', 'second');

  pending.confirm('a.modeller', 'first');

  assert.deepEqual(pending.entries(), [['a.modeller', 'second']]);
});

test('clearing drops every pending edit', () => {
  const pending = new PendingSaves();
  pending.record('a.modeller', 'a');
  pending.record('b.modeller', 'b');

  pending.clear();

  assert.deepEqual(pending.entries(), []);
});

test('discarding an edit leaves the other documents pending', () => {
  const pending = new PendingSaves();
  pending.record('a.modeller', 'a');
  pending.record('b.modeller', 'b');

  pending.discard('a.modeller');

  assert.deepEqual(pending.entries(), [['b.modeller', 'b']]);
});
