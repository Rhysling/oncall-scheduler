import { defineConfig } from 'vitest/config';
import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';

/** Where `dotnet run --project src/OnCall.Api` listens (launchSettings.json, http profile). */
const apiUrl = process.env.ONCALL_API_URL ?? 'http://localhost:5293';

export default defineConfig({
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
