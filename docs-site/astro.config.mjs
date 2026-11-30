// The SSLense documentation site, docs.sslense.com (docs/design/docs-site.md).
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

export default defineConfig({
	site: 'https://docs.sslense.com',
	// No analytics and nothing sent to third parties: search runs in the reader's browser.
	telemetry: false,
	integrations: [
		starlight({
			title: 'SSLense',
			description:
				'Free certificates for IIS from Let\'s Encrypt or any ACME certificate authority, renewed automatically.',
			social: [
				{ icon: 'github', label: 'SSLense on GitHub', href: 'https://github.com/panchalvimaldev/sslense' },
			],
			editLink: {
				baseUrl: 'https://github.com/panchalvimaldev/sslense/edit/main/docs-site/',
			},
			lastUpdated: true,
			customCss: ['./src/styles/sslense.css'],
			sidebar: [
				{
					label: 'Get started',
					items: [
						{ label: 'What SSLense is', slug: 'get-started/what-is-sslense' },
						{ label: 'Requirements', slug: 'get-started/requirements' },
						{ label: 'Install', slug: 'get-started/install' },
						{ label: 'Quick start', slug: 'get-started/quick-start' },
					],
				},
			],
		}),
	],
});
