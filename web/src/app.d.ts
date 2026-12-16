// See https://svelte.dev/docs/kit/types#app.d.ts
// for information about these interfaces
declare global {
	/** The app version shown in the footer: the Fly release, e.g. "v18", or "dev". See vite.config.ts. */
	const __APP_VERSION__: string;
	/** The git commit the build came from, e.g. "0c1f170" ("*" appended for uncommitted changes), or "". */
	const __APP_COMMIT__: string;

	namespace App {
		// interface Error {}
		// interface Locals {}
		// interface PageData {}
		// interface PageState {}
		// interface Platform {}
	}
}

export {};
