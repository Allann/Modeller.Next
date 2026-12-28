import assert from 'node:assert/strict';
import { test } from 'node:test';
import { analyticsUrl } from '../../src/lib/analyticsUrl';

test('removes the model of a share link', () => {
  assert.equal(analyticsUrl('https://modeller.website/playground#s=the-model'), 'https://modeller.website/playground');
});

test('removes unknown query parameters and keeps campaign parameters', () => {
  assert.equal(
    analyticsUrl('https://modeller.website/playground?secret=1&utm_source=news&secret=2'),
    'https://modeller.website/playground?utm_source=news',
  );
});
