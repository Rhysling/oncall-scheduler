<script lang="ts">
	import { page } from '$app/state';

	const tabs = [
		{ href: '/preferences/dates', label: 'Dates' },
		{ href: '/preferences/facilities', label: 'Facilities' }
	];
</script>

<nav class="tabs" aria-label="Preferences">
	{#each tabs as tab (tab.href)}
		<a href={tab.href} aria-current={page.url.pathname === tab.href ? 'page' : undefined}>
			{tab.label}
		</a>
	{/each}
</nav>

<style>
	.tabs {
		display: flex;
		gap: 0.25rem;
		border-bottom: 1px solid var(--border);
		margin-bottom: 1rem;
	}

	a {
		padding: 0.4rem 0.9rem;
		color: var(--muted);
		text-decoration: none;
		border-bottom: 2px solid transparent;
		margin-bottom: -1px;
	}

	a:hover {
		color: var(--text);
	}

	a[aria-current='page'] {
		color: var(--accent);
		border-bottom-color: var(--accent);
		font-weight: 600;
	}
</style>
