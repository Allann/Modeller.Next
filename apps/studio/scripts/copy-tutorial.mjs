// Copies the model at the end of each "Learn to model" step into public/tutorial, so the browser can
// fetch the answers of the playground tutorial. The guide stays the only place where they are written.
import { mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const guide = path.resolve(here, '..', '..', '..', 'docs', 'guides', 'learn-to-model');
const target = path.resolve(here, '..', 'public', 'tutorial');

const models = readdirSync(guide)
  .filter((name) => /^\d-.*\.mdx$/.test(name))
  .sort()
  .map((name) => {
    const page = readFileSync(path.join(guide, name), 'utf8').replaceAll('\r\n', '\n');
    const model = /^```text title="(model\/[^"]+)"\n(.*?)^```$/ms.exec(page);
    if (!model) throw new Error(`${name} does not show a full model.`);
    return { path: model[1], content: model[2] };
  });

mkdirSync(target, { recursive: true });
writeFileSync(path.join(target, 'models.json'), JSON.stringify(models));
console.log(`Copied ${models.length} tutorial models into ${target}`);
