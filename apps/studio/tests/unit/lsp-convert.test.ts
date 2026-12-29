import assert from 'node:assert/strict';
import { test } from 'node:test';
import { toCompletionText, toLocations, toMarkdown, toMonacoRange } from '../../src/lib/lsp/convert';

const lspRange = { start: { line: 2, character: 4 }, end: { line: 2, character: 9 } };
const monacoRange = { startLineNumber: 3, startColumn: 5, endLineNumber: 3, endColumn: 10 };

test('a range counts from 1 in Monaco', () => {
  assert.deepEqual(toMonacoRange(lspRange), monacoRange);
});

test('hover text comes from a markdown object or a string', () => {
  assert.deepEqual(toMarkdown({ kind: 'markdown', value: '**entity**' }), { value: '**entity**' });
  assert.deepEqual(toMarkdown('plain'), { value: 'plain' });
  assert.equal(toMarkdown(null), undefined);
});

test('one location and a list of locations are both accepted', () => {
  const location = { uri: 'file:///workspace/a.modeller', range: lspRange };
  assert.deepEqual(toLocations(location), [location]);
  assert.deepEqual(toLocations([location, location]), [location, location]);
  assert.deepEqual(toLocations(null), []);
});

test('completion inserts the text and range that the server gives, with its quotation marks', () => {
  const item = { label: 'Loan item', textEdit: { range: lspRange, newText: '"Loan item"' } };
  const word = { startLineNumber: 1, startColumn: 1, endLineNumber: 1, endColumn: 1 };
  assert.deepEqual(toCompletionText(item, word), { insertText: '"Loan item"', range: monacoRange, isSnippet: false });
  assert.deepEqual(toCompletionText({ label: 'end' }, word), { insertText: 'end', range: word, isSnippet: false });
  assert.equal(toCompletionText({ ...item, insertTextFormat: 2 }, word).isSnippet, true);
});
