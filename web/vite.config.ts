import { defineConfig } from 'vitest/config';
import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';
import { execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

/** Where `dotnet run --project src/OnCall.Api` listens (launchSettings.json, http profile). */
const apiUrl = process.env.ONCALL_API_URL ?? 'http://localhost:5293';

/**
 * The version in the footer. deploy.ps1 passes APP_VERSION (the Fly release this deploy becomes, e.g. "v18") and
 * APP_COMMIT into the Docker build, which has no .git. Locally the commit comes from git.
 */
function gitCommit(): string {
	try {
		const sha = execSync('git rev-parse --short HEAD', { encoding: 'utf8' }).trim();
		const dirty =
			execSync('git status --porcelain -- src web deploy Dockerfile OnCallScheduler.slnx', {
				cwd: fileURLToPath(new URL('..', import.meta.url)),
				encoding: 'utf8'
			}).trim() !== '';
		return dirty ? `${sha}*` : sha;
	} catch {
		return '';
	}
}
const appVersion = process.env.APP_VERSION || 'dev';
const appCommit = process.env.APP_COMMIT || gitCommit();

export default defineConfig({
	define: {
		__APP_VERSION__: JSON.stringify(appVersion),
		__APP_COMMIT__: JSON.stringify(appCommit)
	},
	plugins: [
		sveltekit({
			compilerOptions: {
				// Force runes mode for the project, except for libraries. Can be removed in svelte 6.
				runes: ({ filename }) =>
					filename.split(/[/\\]/).includes('node_modules') ? undefined : true
			},

			// A single-page app: the API serves build/ from wwwroot and falls back to index.html for
			// client-side routes. Nothing is prerendered, so index.html can't clash with a home page.
			adapter: adapter({ fallback: 'index.html' })
		})
	],
	server: {
		// Same origin in development too, so the SameSite=Strict auth cookie just works.
		proxy: { '/api': apiUrl }
	},
	test: {
		expect: { requireAssertions: true },
		projects: [
			{
				extends: './vite.config.ts',
				test: {
					name: 'server',
					environment: 'node',
					include: ['src/**/*.{test,spec}.{js,ts}'],
					exclude: ['src/**/*.svelte.{test,spec}.{js,ts}']
				}
			}
		]
	}
});
