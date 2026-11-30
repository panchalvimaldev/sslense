// Runs before every build: copies what the site shares with the repository, so it has one source.
// - docs/images: the app's screenshots, which the GUI tests render.
import { cpSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const site = join(dirname(fileURLToPath(import.meta.url)), '..');
const repository = join(site, '..');

mkdirSync(join(site, 'public', 'images'), { recursive: true });
cpSync(join(repository, 'docs', 'images'), join(site, 'public', 'images'), {
	recursive: true,
	filter: (source) => !/\.(md|txt)$/i.test(source),
});

console.log('Copied docs/images to site/public/images.');
