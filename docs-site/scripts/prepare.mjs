// Runs before every build: brings in what the site shares with the repository, so each has one source.
// - docs/images: the app's screenshots, which the GUI tests render.
// - the favicon, from assets/branding.
// - the pages below, from docs/ and the repository's root. docs/cli.md and docs/errors.md are generated from the code, and tests keep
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

/** Copied from docs/ and the repository's root: where each goes on the site, and whether it is generated (and so has nothing to edit). */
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
	{ from: 'docs/migration.md', slug: 'guides/moving-to-sslense', title: 'Moving to SSLense',
		description: 'Move from another ACME client, from certificates installed by hand, or from scripts, one site at a time.' },
	{ from: 'docs/runbooks/certificate-about-to-expire.md', slug: 'help/renewal-keeps-failing', title: 'Renewal keeps failing',
		description: 'A certificate is about to expire and its renewal keeps failing: what to check, in order.' },
	{ from: 'docs/runbooks/site-serves-wrong-certificate.md', slug: 'help/wrong-certificate', title: 'A site serves the wrong certificate',
		description: 'Browsers warn after a renewal, or a client broke: find what is served, and roll back if needed.' },
	{ from: 'docs/runbooks/service-not-running.md', slug: 'help/service-not-running', title: 'The service is not running',
		description: 'The renewal service has stopped, or no hourly check completes.' },
	{ from: 'docs/runbooks/compromised-key-or-account.md', slug: 'help/compromised-key', title: 'A key may have been copied',
		description: 'Revoke and replace certificates, and replace the ACME account key, after a key may have leaked.' },
	{ from: 'docs/runbooks/move-or-restore-server.md', slug: 'help/move-or-restore', title: 'Move or restore a server',
		description: 'Move SSLense to another server, or restore it after a rebuild.' },
	{ from: 'docs/threat-model.md', slug: 'security/threat-model', title: 'Threat model',
		description: 'What SSLense protects, from whom, and how.' },
	{ from: 'SECURITY.md', slug: 'security/reporting', title: 'Reporting a vulnerability',
		description: 'How to report a security problem privately, and what to expect.' },
	{ from: 'CONTRIBUTING.md', slug: 'contributing', title: 'Contributing',
		description: 'Build and test SSLense, the ground rules, and signing off your commits.' },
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

cpSync(join(repository, 'assets', 'branding', 'sslense-icon.svg'), join(site, 'public', 'favicon.svg'));

console.log(`Copied docs/images, the favicon and ${pages.length} pages.`);
