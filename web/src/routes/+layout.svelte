<script lang="ts">
	import '../app.css';
	import { afterNavigate, goto, invalidate } from '$app/navigation';
	import { page } from '$app/state';
	import { api, setUnauthorizedHandler } from '#lib/api/client.ts';
	import type { LayoutProps } from './$types';

	let { data, children }: LayoutProps = $props();

	const links = [
		{ href: '/schedules', label: 'Schedules' },
		{ href: '/providers', label: 'Providers' },
		{ href: '/facilities', label: 'Facilities' },
		{ href: '/holidays', label: 'Holidays' },
		{ href: '/preferences/dates', label: 'Preferences', section: '/preferences' },
		{ href: '/rules', label: 'Rules' },
		{ href: '/admin/settings', label: 'Admin', section: '/admin' }
	];

	// A call that gets 401 means the session expired: back to sign-in, then return here.
	setUnauthorizedHandler(() => {
		if (page.url.pathname !== '/login')
			goto(`/login?next=${encodeURIComponent(page.url.pathname + page.url.search)}`);
	});

	/** The menu on narrow screens (900px and under), where the links don't fit in the header. */
	let menuOpen = $state(false);
	afterNavigate(() => (menuOpen = false));

	/** The printable schedules open in their own window, laid out for a letter page: no header or footer. */
	const isPrint = $derived(page.url.pathname.startsWith('/schedules/print'));
	const year = new Date().getFullYear();
	/** Set at build time (vite.config.ts): the Fly release number and commit for a deploy, "dev" locally. */
	const version = __APP_COMMIT__ ? `${__APP_VERSION__} · ${__APP_COMMIT__}` : __APP_VERSION__;

	async function logout() {
		await api.POST('/api/auth/logout');
		await invalidate('app:session');
	}
</script>

<svelte:window onkeydown={(e) => e.key === 'Escape' && (menuOpen = false)} />

<svelte:head>
	<title>OnCall Scheduler</title>
</svelte:head>

<div class="page">
	<!-- The printable schedules open in their own window: no navigation there. -->
	{#if data.user && !isPrint}
		<header class:open={menuOpen}>
			<a class="brand" href="/">OnCall Scheduler</a>
			<button
				class="menu-button"
				aria-expanded={menuOpen}
				aria-controls="menu"
				onclick={() => (menuOpen = !menuOpen)}
			>
				{menuOpen ? 'Close' : 'Menu'}
			</button>
			<div class="menu" id="menu">
				<nav aria-label="Main">
					{#each data.isAdmin ? links : [] as link (link.href)}
						<a
							href={link.href}
							aria-current={page.url.pathname.startsWith(link.section ?? link.href)
								? 'page'
								: undefined}
						>
							{link.label}
						</a>
					{/each}
				</nav>
				<span class="user">
					<a
						href="/account"
						title="Your account"
						aria-current={page.url.pathname === '/account' ? 'page' : undefined}
					>
						{data.user.name}
					</a>
					<button class="link" onclick={logout}>Sign out</button>
				</span>
			</div>
		</header>
	{/if}

	<main>
		{@render children()}
	</main>

	{#if !isPrint}
		<footer>
			<span class="copyright">&copy;{year} Comprehensive Spine Surgery, LLC</span>
			<span class="version" title="App version">{version}</span>
		</footer>
	{/if}
</div>

<style>
	/* Header, content, footer: the footer follows the content, and sits at the bottom of the window when the
	   content is short. */
	.page {
		display: flex;
		flex-direction: column;
		min-height: 100vh;
		min-height: 100dvh;
	}

	main {
		flex: 1 0 auto;
	}

	footer {
		margin-top: 2rem;
		padding: 0.9rem 1.25rem calc(0.9rem + env(safe-area-inset-bottom));
		background: var(--surface);
		border-top: 1px solid var(--border);
		color: var(--muted);
		font-size: 0.85rem;
		letter-spacing: 0.01em;
		/* The copyright stays centred on the page; the version sits on the right. */
		display: grid;
		grid-template-columns: 1fr auto 1fr;
		align-items: baseline;
		gap: 1rem;
	}

	.copyright {
		grid-column: 2;
		text-align: center;
	}

	.version {
		grid-column: 3;
		justify-self: end;
		font-size: 0.75rem;
		font-variant-numeric: tabular-nums;
		white-space: nowrap;
	}

	/* Phones: no room beside the copyright, so the version goes under it. */
	@media (max-width: 640px) {
		footer {
			grid-template-columns: 1fr;
			gap: 0.2rem;
		}

		.copyright,
		.version {
			grid-column: 1;
			justify-self: center;
		}
	}

	header {
		display: flex;
		align-items: center;
		gap: 1.5rem;
		padding: 0.6rem 1.25rem;
		background: var(--surface);
		border-bottom: 1px solid var(--border);
	}

	.brand {
		font-weight: 700;
		color: var(--text);
		text-decoration: none;
		white-space: nowrap;
	}

	.menu {
		display: flex;
		align-items: center;
		gap: 1.5rem;
		flex: 1;
	}

	.menu-button {
		display: none;
	}

	nav {
		display: flex;
		gap: 0.25rem;
		flex: 1;
	}

	nav a {
		padding: 0.3rem 0.7rem;
		border-radius: var(--radius);
		color: var(--muted);
		text-decoration: none;
	}

	nav a:hover {
		background: var(--accent-soft);
		color: var(--text);
	}

	nav a[aria-current='page'] {
		background: var(--accent-soft);
		color: var(--accent);
		font-weight: 600;
	}

	.user {
		color: var(--muted);
		display: flex;
		gap: 0.75rem;
		white-space: nowrap;
	}

	main {
		padding: 1.25rem;
		max-width: 1400px;
	}

	/* Tablets in portrait and phones: the links move into a menu that a button opens. */
	@media (max-width: 900px) {
		header {
			flex-wrap: wrap;
			justify-content: space-between;
			gap: 0.5rem;
			padding: 0.5rem 0.75rem;
		}

		.menu-button {
			display: block;
			min-width: 5rem;
		}

		.menu {
			display: none;
			flex: 1 1 100%;
			flex-direction: column;
			align-items: stretch;
			gap: 0.5rem;
			padding: 0.25rem 0 0.5rem;
		}

		header.open .menu {
			display: flex;
		}

		nav {
			display: grid;
			grid-template-columns: repeat(auto-fill, minmax(9rem, 1fr));
			gap: 0.3rem;
		}

		nav a {
			padding: 0.65rem 0.75rem;
			background: #f3f4f6;
		}

		.user {
			justify-content: space-between;
			align-items: center;
			border-top: 1px solid var(--border);
			padding-top: 0.6rem;
		}
	}

	@media (max-width: 640px) {
		main {
			padding: 0.75rem;
		}
	}
</style>
