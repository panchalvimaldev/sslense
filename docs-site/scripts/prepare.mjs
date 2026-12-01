// Runs before every build: brings in what the site shares with the repository, so each has one source.
// - docs/images: the app's screenshots, which the GUI tests render.
// - the reference pages below, from docs/. docs/cli.md and docs/errors.md are generated from the code, and tests keep
//   them in step with it (docs/design/docs-site.md).
import { cpSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, posix } from 'node:path';
import { fileURLToPath } from 'node:url';

const site = join(dirname(fileURLToPath(import.meta.url)), '..');
const repository = join(site, '..');
const github = 'https://github.com/panchalvimaldev/sslense/blob/main/';

mkdirSync(join(site, 'public', 'images'), { recursive: true });
cpSync(join(repository, 'docs', 'images'), join(site, 'public', 'images'), {
	recursive: true,
	filter: (source) => !/\.(md|txt)$/i.test(source),
});

/** Copied from docs/: where each goes on the site, and whether it is generated (and so has nothing to edit). */
const pages = [
	{ from: 'docs/cli.md', slug: 'reference/cli', title: 'Command line', generated: true,
		description: 'Every SSLense.Cli command and option, generated from the command line itself.' },
	{ from: 'docs/errors.md', slug: 'reference/error-codes', title: 'Error codes', generated: true,
		description: 'Every SSLense error code, what it means, and what to do about it.' },
	{ from: 'docs/network-requirements.md', slug: 'reference/network', title: 'Network requirements',
		description: 'The firewall, DNS and proxy access SSLense needs.' },
	{ from: 'docs/upgrading.md', slug: 'reference/upgrading', title: 'Upgrading and known issues',
		description: 'How to upgrade, which versions can read which data, and the known issues.' },
	{ from: 'docs/release-notes.md', slug: 'reference/release-notes', title: 'Release notes',
		description: 'What changed in each SSLense release.' },
];
const siteUrlFor = new Map(pages.map((page) => [page.from, `/${page.slug}/`]));

/** A link relative to the copied file: to the site's page when it is one of these, otherwise to the file on GitHub. */
function rewrite(markdown, from) {
	return markdown.replace(/\]\((?!https?:|mailto:|#)([^)\s]+)\)/g, (match, target) => {
		const [path, anchor] = target.split('#');
		const resolved = posix.normalize(posix.join(posix.dirname(from), path));
		const local = siteUrlFor.get(resolved);
		return `](${local ?? github + resolved}${anchor ? `#${anchor}` : ''})`;
	});
}

const quote = (value) => `'${value.replaceAll("'", "''")}'`;
for (const page of pages) {
	const source = readFileSync(join(repository, page.from), 'utf8').replace(/\r\n/g, '\n');
	const body = rewrite(source.replace(/^# .*\n+/, ''), page.from);
	const frontmatter = [
		'---',
		`title: ${quote(page.title)}`,
		`description: ${quote(page.description)}`,
		// Generated pages are not edited by hand; the others are edited in docs/, not here.
		`editUrl: ${page.generated ? 'false' : quote(`https://github.com/panchalvimaldev/sslense/edit/main/${page.from}`)}`,
		'lastUpdated: false',
		'---',
		'',
	].join('\n');
	const target = join(site, 'src', 'content', 'docs', `${page.slug}.md`);
	mkdirSync(dirname(target), { recursive: true });
	writeFileSync(target, frontmatter + body);
}

console.log(`Copied docs/images and ${pages.length} reference pages.`);
