<script lang="ts">
	import '../app.css';
	import { goto, invalidate } from '$app/navigation';
	import { page } from '$app/state';
	import { api, setUnauthorizedHandler } from '#lib/api/client.ts';
	import type { LayoutProps } from './$types';

	let { data, children }: LayoutProps = $props();

	const links = [
		{ href: '/schedules', label: 'Schedules' },
		{ href: '/providers', label: 'Providers' },
		{ href: '/facilities', label: 'Facilities' },
		{ href: '/holidays', label: 'Holidays' },
		{ href: '/history', label: 'History' },
		{ href: '/preferences/dates', label: 'Preferences', section: '/preferences' },
		{ href: '/rules', label: 'Rules' },
		{ href: '/settings', label: 'Settings' },
		{ href: '/users', label: 'Users' }
	];

	// A call that gets 401 means the session expired: back to sign-in, then return here.
	setUnauthorizedHandler(() => {
		if (page.url.pathname !== '/login')
			goto(`/login?next=${encodeURIComponent(page.url.pathname + page.url.search)}`);
	});

	async function logout() {
		await api.POST('/api/auth/logout');
		await invalidate('app:session');
	}
</script>

<svelte:head>
	<title>OnCall Scheduler</title>
</svelte:head>

<!-- The printable schedules open in their own window: no navigation there. -->
{#if data.user && !page.url.pathname.startsWith('/schedules/print')}
	<header>
		<a class="brand" href="/">OnCall Scheduler</a>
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
	</header>
{/if}

<main>
	{@render children()}
</main>

<style>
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
	}

	main {
		padding: 1.25rem;
		max-width: 1400px;
	}
</style>
