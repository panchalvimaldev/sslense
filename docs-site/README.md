# docs.sslense.com

Not to be confused with `site/`, the sslense.com website.

The SSLense documentation site, built with [Starlight](https://starlight.astro.build/). The plan is in [docs/design/docs-site.md](../docs/design/docs-site.md).

## Work on it

Node.js 22.23 or later:

```powershell
cd docs-site
npm ci          # exact versions from the lockfile; install scripts are off (.npmrc)
npm run dev     # http://localhost:4321, reloads as you edit
npm run build   # what the Docs workflow publishes
```

## Where things are

- **Pages:** `src/content/docs/`, one Markdown file per page. The sidebar is in `astro.config.mjs`.
- **Screenshots:** copied from `docs/images` at every build (`scripts/prepare.mjs`), so they come from one place. Refer to them as `/images/<file>.png`.
- **Colours:** `src/styles/sslense.css`, matching the app.

## Writing

- Write for an IIS administrator doing a task: what to choose in the app, and the same from the command line.
- Use the app's labels exactly as it shows them.
- Every page gets an "Edit this page" link, and every pull request that touches `docs-site/` builds the site, so a broken page fails before merge.

## Packages

They run only when the site is built and never reach the MSI. Versions are exact, and Dependabot proposes new ones only once they are two weeks old.
