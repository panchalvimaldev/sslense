// The SSLense documentation site, docs.sslense.com (docs/design/docs-site.md).
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

export default defineConfig({
	site: 'https://docs.sslense.com',
	// No analytics and nothing sent to third parties: search runs in the reader's browser.
	telemetry: false,
	markdown: {
		// Exact characters: typographic quotes and dashes would turn --names into –names in text copied from a page.
		smartypants: false,
	},
	integrations: [
		starlight({
			title: 'SSLense',
			description:
				'Free certificates for IIS from Let\'s Encrypt or any ACME certificate authority, renewed automatically.',
			social: [
				{ icon: 'github', label: 'SSLense on GitHub', href: 'https://github.com/panchalvimaldev/sslense' },
			],
			// Link previews (Open Graph and X): the website's image, the right size for both.
			head: [
				{ tag: 'meta', attrs: { property: 'og:image', content: 'https://sslense.com/og-image.png' } },
				{ tag: 'meta', attrs: { property: 'og:image:width', content: '1200' } },
				{ tag: 'meta', attrs: { property: 'og:image:height', content: '630' } },
				{ tag: 'meta', attrs: { property: 'og:image:alt', content: 'SSLense: free SSL certificates for IIS, installed and renewed automatically.' } },
				{ tag: 'meta', attrs: { name: 'twitter:image', content: 'https://sslense.com/og-image.png' } },
			],
			editLink: {
				baseUrl: 'https://github.com/panchalvimaldev/sslense/edit/main/docs-site/',
			},
			lastUpdated: true,
			customCss: ['./src/styles/sslense.css'],
			components: {
				// Adds the sslense.com menu beside the GitHub icon.
				SocialIcons: './src/components/SocialIcons.astro',
			},
			sidebar: [
				{
					label: 'Get started',
					items: [
						{ label: 'What SSLense is', slug: 'get-started/what-is-sslense' },
						{ label: 'Requirements', slug: 'get-started/requirements' },
						{ label: 'Install', slug: 'get-started/install' },
						{ label: 'Quick start', slug: 'get-started/quick-start' },
						{ label: 'The app', slug: 'get-started/the-app' },
					],
				},
				{
					label: 'Guides',
					items: [
						{ label: 'HTTP validation', slug: 'guides/http-validation' },
						{ label: 'DNS validation and wildcards', slug: 'guides/dns-validation' },
						{ label: 'DNS providers', slug: 'guides/dns-providers' },
						{ label: 'Sites, names and certificates', slug: 'guides/certificates' },
						{ label: 'Certificates you bought', slug: 'guides/bought-certificates' },
						{ label: 'Certificate authorities and keys', slug: 'guides/certificate-authorities' },
						{ label: 'Deployment steps', slug: 'guides/deployment-steps' },
						{ label: 'Renewing safely', slug: 'guides/renewing' },
						{ label: 'Notifications and reminders', slug: 'guides/notifications' },
						{ label: 'Day-to-day tools', slug: 'guides/day-to-day' },
						{ label: 'Automation', slug: 'guides/automation' },
						{ label: 'Moving to SSLense', slug: 'guides/moving-to-sslense' },
					],
				},
				{
					label: 'When something goes wrong',
					items: [
						{ label: 'Troubleshooting', slug: 'help/troubleshooting' },
						{ label: 'Renewal keeps failing', slug: 'help/renewal-keeps-failing' },
						{ label: 'A site serves the wrong certificate', slug: 'help/wrong-certificate' },
						{ label: 'The service is not running', slug: 'help/service-not-running' },
						{ label: 'A key may have been copied', slug: 'help/compromised-key' },
						{ label: 'Move or restore a server', slug: 'help/move-or-restore' },
					],
				},
				{
					label: 'Reference',
					items: [
						{ label: 'Command line', slug: 'reference/cli' },
						{ label: 'Error codes', slug: 'reference/error-codes' },
						{ label: 'Data and settings', slug: 'reference/data' },
						{ label: 'Network requirements', slug: 'reference/network' },
						{ label: 'Upgrading and known issues', slug: 'reference/upgrading' },
						{ label: 'Release notes', slug: 'reference/release-notes' },
					],
				},
				{
					label: 'Security',
					items: [
						{ label: 'How SSLense keeps you safe', slug: 'security/overview' },
						{ label: 'Threat model', slug: 'security/threat-model' },
						{ label: 'Reporting a vulnerability', slug: 'security/reporting' },
						{ label: 'Privacy policy', slug: 'privacy' },
					],
				},
				{ label: 'Contributing', slug: 'contributing' },
			],
		}),
	],
});
