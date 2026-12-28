import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { test } from 'node:test';
import { TEMPLATE_PACK_FILES, TEMPLATE_PACK_ROOT } from '../../src/lib/playground/template-pack';

const ORDERING = path.resolve(__dirname, '../../../../samples/ordering');

for (const file of TEMPLATE_PACK_FILES) {
  test(`the playground copy of ${path.posix.relative(TEMPLATE_PACK_ROOT, file.path)} is the same as the ordering sample`, async () => {
    const source = await readFile(path.join(ORDERING, file.path), 'utf8');

    assert.equal(file.content, source.replaceAll('\r\n', '\n'));
  });
}
