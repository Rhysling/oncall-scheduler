<script lang="ts">
	import { api, call, messageOf } from '#lib/api/client.ts';
	import SectionTabs from '#lib/components/SectionTabs.svelte';
	import { shortDate, toIso } from '#lib/dates.ts';
	import { FACILITY_DEFAULT, FACILITY_LEVELS } from '#lib/preferences.ts';
	import { phone } from '#lib/viewport.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const key = (providerId: number, facilityId: number) => `${providerId}|${facilityId}`;

	/** Entered preferences, keyed provider|facility. Missing means the default. */
	let entries = $derived(
		new Map(data.preferences.map((p) => [key(p.providerId, p.facilityId), p.value]))
	);

	let error = $state('');
	let busy = $state(false);
	let gridVersion = $state(0); // bumped to redraw the selects after a failed edit

	const now = new Date();
	const today = toIso(now.getFullYear(), now.getMonth() + 1, now.getDate());

	/**
	 * A facility whose Closes date has passed needs no future coverage, so it is hidden by default. It stays
	 * in the database for history, keeps its preferences, and reopens when its Closes date is changed.
	 */
	const hasClosed = (f: { activeTo?: string | null }) => !!f.activeTo && f.activeTo < today;
	let showClosed = $state(false);
	const closedCount = $derived(data.facilities.filter(hasClosed).length);
	const facilities = $derived(data.facilities.filter((f) => showClosed || !hasClosed(f)));

	const valueOf = (providerId: number, facilityId: number) =>
		entries.get(key(providerId, facilityId)) ?? FACILITY_DEFAULT;

	/** Saves a preference. The default is stored as no entry, so changing the default later is not hidden. */
	function setCell(providerId: number, facilityId: number, raw: string) {
		const value = Number(raw);
		busy = true;
		error = '';
		const path = { params: { path: { providerId, facilityId } } };
		(async () => {
			try {
				if (value === FACILITY_DEFAULT)
					await call(api.DELETE('/api/preferences/facilities/{providerId}/{facilityId}', path));
				else
					await call(
						api.PUT('/api/preferences/facilities/{providerId}/{facilityId}', {
							...path,
							body: { value }
						})
					);
				const next = new Map(entries);
				if (value === FACILITY_DEFAULT) next.delete(key(providerId, facilityId));
				else next.set(key(providerId, facilityId), value);
				entries = next;
			} catch (e) {
				error = messageOf(e);
				gridVersion++;
			} finally {
				busy = false;
			}
		})();
	}

	/** On a phone the grid is too wide, so the page shows one provider's facilities at a time. */
	let pickedId = $state<number | null>(null);
	const picked = $derived(data.providers.find((p) => p.id === pickedId) ?? data.providers[0]);

	/** Providers who can work at each facility (anything but Cannot). */
	const eligible = $derived(
		new Map(
			facilities.map((f) => [f.id, data.providers.filter((p) => valueOf(p.id, f.id) !== 0).length])
		)
	);
</script>

<svelte:head>
	<title>Facility preferences · OnCall Scheduler</title>
</svelte:head>

<h1>Preferences</h1>
<SectionTabs section="Preferences" />

<p class="muted small">
	How much each provider prefers each facility, from 1 (least) to 5 (most). The default is 3. Cannot
	(0) is a hard rule: the provider is never assigned there. Higher preferences make an assignment
	more likely but never force it. In a schedule’s score, an assignment below 3 adds cost, one above
	3 earns a credit, and 3 counts as nothing.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

{#if closedCount > 0}
	<label class="row small muted toggle">
		<input type="checkbox" bind:checked={showClosed} />
		Show {closedCount}
		{closedCount === 1 ? 'facility' : 'facilities'} that closed permanently (Closes date passed), to set
		preferences before a reopening
	</label>
{/if}

{#if data.providers.length === 0 || data.facilities.length === 0}
	<p class="muted">Add providers and facilities first.</p>
{:else if facilities.length === 0}
	<p class="muted">Every facility has closed permanently.</p>
{:else if phone.current}
	<div class="card picker">
		<label class="field">
			Show provider
			<select
				value={String(picked.id)}
				onchange={(e) => (pickedId = Number(e.currentTarget.value))}
			>
				{#each data.providers as p (p.id)}
					<option value={String(p.id)}>{p.name} ({p.shortName})</option>
				{/each}
			</select>
		</label>
	</div>
	{#key gridVersion}
		<ul class="facility-list" aria-label="{picked.name}'s facility preferences">
			{#each facilities as f (f.id)}
				{@const value = valueOf(picked.id, f.id)}
				{@const n = eligible.get(f.id) ?? 0}
				<li>
					<span class="name">
						{f.name} <span class="code">{f.code}</span>
						<span class="small muted" class:warn={n < 2 && !hasClosed(f)}>
							{#if hasClosed(f)}closed {shortDate(f.activeTo!)} ·
							{/if}{n} of {data.providers.length} can work here
						</span>
					</span>
					<select
						class="v{value}"
						aria-label="{picked.name} at {f.name}"
						value={String(value)}
						disabled={busy}
						onchange={(e) => setCell(picked.id, f.id, e.currentTarget.value)}
					>
						{#each FACILITY_LEVELS as l (l.value)}
							<option value={String(l.value)}>{l.label}</option>
						{/each}
					</select>
				</li>
			{/each}
		</ul>
	{/key}
{:else}
	{#key gridVersion}
		<div class="table-scroll">
			<table class="grid">
				<thead>
					<tr>
						<th>Provider</th>
						{#each facilities as f (f.id)}
							<th>
								{f.name} <span class="code">{f.code}</span>
								{#if hasClosed(f)}<div class="small muted">
										closed {shortDate(f.activeTo!)}
									</div>{/if}
							</th>
						{/each}
					</tr>
				</thead>
				<tbody>
					{#each data.providers as p (p.id)}
						<tr>
							<th scope="row">{p.name} <span class="short-name">{p.shortName}</span></th>
							{#each facilities as f (f.id)}
								{@const value = valueOf(p.id, f.id)}
								<td>
									<select
										class="v{value}"
										aria-label="{p.name} at {f.name}"
										value={String(value)}
										disabled={busy}
										onchange={(e) => setCell(p.id, f.id, e.currentTarget.value)}
									>
										{#each FACILITY_LEVELS as l (l.value)}
											<option value={String(l.value)} title={l.hint}>{l.label}</option>
										{/each}
									</select>
								</td>
							{/each}
						</tr>
					{/each}
				</tbody>
				<tfoot>
					<tr>
						<th scope="row" class="small">Can work here</th>
						{#each facilities as f (f.id)}
							{@const n = eligible.get(f.id) ?? 0}
							<td class="small" class:warn={n < 2 && !hasClosed(f)}>
								{n} of {data.providers.length}
							</td>
						{/each}
					</tr>
				</tfoot>
			</table>
		</div>
	{/key}
{/if}

<style>
	.grid th,
	.grid td {
		padding: 0.25rem 0.4rem;
	}

	.grid tbody th {
		font-weight: 500;
		background: var(--surface);
		white-space: nowrap;
	}

	.grid select {
		width: 8rem;
		padding: 0.15rem 0.3rem;
	}

	select.v0 {
		background: #f6c9c4;
		color: var(--danger);
		font-weight: 600;
	}

	select.v1 {
		background: var(--danger-soft);
		color: var(--danger);
	}

	select.v2 {
		background: #fdf4f3;
	}

	select.v3 {
		color: var(--muted);
	}

	select.v4 {
		background: var(--ok-soft);
	}

	select.v5 {
		background: #cdebd9;
		color: var(--ok);
		font-weight: 600;
	}

	.toggle {
		margin-bottom: 0.75rem;
	}

	tfoot th,
	tfoot td {
		background: #eef0f3;
	}

	/* The phone layout: one provider, a row per facility. */
	.picker {
		margin-bottom: 0.75rem;
	}

	.facility-list {
		list-style: none;
		margin: 0;
		padding: 0;
		background: var(--surface);
		border: 1px solid var(--border);
		border-radius: var(--radius);
	}

	.facility-list li {
		display: grid;
		grid-template-columns: minmax(0, 1fr) 9rem;
		align-items: center;
		gap: 0.5rem;
		padding: 0.4rem 0.6rem;
		border-bottom: 1px solid var(--border);
	}

	.facility-list li:last-child {
		border-bottom: none;
	}

	.facility-list .name {
		font-weight: 500;
	}

	.facility-list .name .small {
		display: block;
		font-weight: 400;
	}

	.facility-list .warn {
		color: var(--danger);
		font-weight: 600;
	}

	.facility-list select {
		width: 100%;
	}

	td.warn {
		color: var(--danger);
		font-weight: 600;
	}
</style>
