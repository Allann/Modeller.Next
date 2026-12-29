import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import { OWN_MODEL_STEP, TUTORIAL_STEPS, startDocument, type TutorialModel } from '../../src/lib/playground/tutorial';

// The record is the real analysis of each guide step. TutorialAnalysisFixtureTests.cs keeps it correct.
const root = path.resolve(import.meta.dirname, '..', '..');
const analyses = JSON.parse(readFileSync(path.join(root, 'tests/fixtures/tutorial-analysis.json'), 'utf8')) as Omit<TutorialModel, 'documents'>[];
const guide = path.resolve(root, '../../docs/guides/learn-to-model');

function answer(step: number): TutorialModel {
  const page = readFileSync(path.join(guide, `${TUTORIAL_STEPS[step].guidePage}.mdx`), 'utf8').replaceAll('\r\n', '\n');
  const [, file, content] = /^```text title="(model\/[^"]+)"\n(.*?)^```$/ms.exec(page)!;
  return { ...analyses[step], documents: [{ path: file, content }] };
}

function before(step: number): TutorialModel {
  return step === 0 || step === OWN_MODEL_STEP ? { outline: [], hints: [], documents: [startDocument(step)] } : answer(step - 1);
}

for (const [index, step] of TUTORIAL_STEPS.entries()) {
  test(`step ${index + 1}: the answer of the guide passes each check`, () => {
    assert.deepEqual(step.checks.filter((check) => !check.passes(answer(index))).map((check) => check.task), []);
  });

  test(`step ${index + 1}: no check passes before the learner starts`, () => {
    assert.deepEqual(step.checks.filter((check) => check.passes(before(index))).map((check) => check.task), []);
  });
}

test('steps 1 to 6 start with the file that the guide uses, and step 7 with a new one', () => {
  for (const index of TUTORIAL_STEPS.keys()) assert.equal(startDocument(index).path, answer(index).documents[0].path);
});

test('a requirement for a different rule does not pass', () => {
  const model = answer(4);
  const documents = model.documents.map((document) => ({ ...document, content: document.content.replace('requires "Check', 'requires "Other check') }));
  assert.equal(TUTORIAL_STEPS[4].checks.at(-1)!.passes({ ...model, documents }), false);
});

test('a name passes with different capital letters', () => {
  const model = answer(0);
  const outline = model.outline.map((item) => ({ ...item, name: item.name.toUpperCase() }));
  assert.ok(TUTORIAL_STEPS[0].checks.every((check) => check.passes({ ...model, outline })));
});
