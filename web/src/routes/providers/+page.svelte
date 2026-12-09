<script lang="ts">
	import { invalidate } from '$app/navigation';
	import ShortNameInput from '#lib/components/ShortNameInput.svelte';
	import { api, call, messageOf, type FtePeriod, type Provider } from '#lib/api/client.ts';
	import { shortDate, toIso } from '#lib/dates.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const now = new Date();
	const today = toIso(now.getFullYear(), now.getMonth() + 1, now.getDate());

	let error = $state('');
	let busy = $state(false);
	let newName = $state('');
	let newShortName = $state('');
	let newNotes = $state('');
	let newNoBalancing = $state(false);
	let newFrom = $state(today);
	let newFte = $state(100);

	/** The provider being edited, with working copies of its fields. */
	let editing = $state<{
		id: number;
		name: string;
		shortName: string;
		notes: string;
		noBalancing: boolean;
		periods: FtePeriod[];
	} | null>(null);

	function currentFte(id: number): string {
		const p = (data.fte.get(id) ?? []).find((x) => x.from <= today && (!x.to || x.to >= today));
		return p ? `${p.ftePercent}%` : 'not active';
	}

	function periodText(p: FtePeriod): string {
		return `${p.ftePercent}% from ${shortDate(p.from)}${p.to ? ` to ${shortDate(p.to)}` : ''}`;
	}

	/** Runs an API action, then reloads the list; `afterReload` runs once the list shows the saved values. */
	async function run(action: () => Promise<void>, afterReload?: () => void) {
		busy = true;
		error = '';
		try {
			await action();
			await invalidate('app:providers');
			afterReload?.();
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	function add(event: SubmitEvent) {
		event.preventDefault();
		run(async () => {
			const created = await call(
				api.POST('/api/providers', {
					body: {
						name: newName.trim(),
						shortName: newShortName.trim(),
						notes: newNotes.trim() || null,
						noBalancing: newNoBalancing
					}
				})
			);
			await call(
				api.PUT('/api/providers/{id}/fte-periods', {
					params: { path: { id: created.id } },
					body: [{ from: newFrom, to: null, ftePercent: Number(newFte) }]
				})
			);
			newName = '';
			newShortName = '';
			newNotes = '';
			newNoBalancing = false;
		});
	}

	function edit(p: Provider) {
		editing = {
			id: p.id,
			name: p.name,
			shortName: p.shortName,
			notes: p.notes ?? '',
			noBalancing: p.noBalancing ?? false,
			periods: (data.fte.get(p.id) ?? []).map((x) => ({ ...x }))
		};
	}

	function save(event: SubmitEvent) {
		event.preventDefault();
		const e = editing;
		if (!e) return;
		run(
			async () => {
				await call(
					api.PUT('/api/providers/{id}', {
						params: { path: { id: e.id } },
						body: {
							name: e.name.trim(),
							shortName: e.shortName.trim(),
							notes: e.notes.trim() || null,
							noBalancing: e.noBalancing
						}
					})
				);
				await call(
					api.PUT('/api/providers/{id}/fte-periods', {
						params: { path: { id: e.id } },
						body: e.periods.map((p) => ({
							from: p.from,
							to: p.to || null,
							ftePercent: Number(p.ftePercent)
						}))
					})
				);
			},
			() => (editing = null)
		);
	}

	function remove(p: Provider) {
		if (
			!confirm(
				`Delete ${p.name}? This is refused if they appear in any schedule or history; end their FTE period instead.`
			)
		)
			return;
		run(() => call(api.DELETE('/api/providers/{id}', { params: { path: { id: p.id } } })));
	}
</script>

<svelte:head>
	<title>Providers · OnCall Scheduler</title>
</svelte:head>

<h1>Providers</h1>

<p class="muted">
	A provider is scheduled only on days covered by an FTE period. Part-time providers get a
	proportionally smaller share of days, weekends and holidays. To record someone leaving, give their
	last period an end date.
</p>
<p class="muted">
	A <strong>no balancing</strong> provider is left out of all balancing. They are scheduled first, and
	only on days or facilities they prefer (a preferred or Must date, or a facility preference of 4–5),
	never where a preference is negative. They take every such slot they can; everyone else shares the rest.
	Their consecutive-day and monthly maximums are always enforced. Placing them by hand in a schedule pins
	the slot, which allows any date except a Forbidden one, at a facility they don’t dislike.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

<div class="table-scroll">
	<table class="sticky-first">
		<thead>
			<tr>
				<th>Name</th><th>Short name</th><th>Balancing</th><th>FTE today</th><th>FTE periods</th><th>
					Notes
				</th><th></th>
			</tr>
		</thead>
		<tbody>
			{#each data.providers as p (p.id)}
				{#if editing?.id === p.id}
					<tr class="editing">
						<td colspan="7">
							<form class="edit" onsubmit={save}>
								<div class="row">
									<label class="field">Name <input bind:value={editing.name} required /></label>
									<label class="field">
										Short name <ShortNameInput bind:value={editing.shortName} />
									</label>
									<label class="field grow">Notes <input bind:value={editing.notes} /></label>
									<label class="row small check">
										<input type="checkbox" bind:checked={editing.noBalancing} /> No balancing
									</label>
								</div>
								<fieldset>
									<legend>FTE periods</legend>
									{#each editing.periods as period, i (i)}
										<div class="row">
											<label class="field">
												From <input type="date" bind:value={period.from} required />
											</label>
											<label class="field">
												To (optional) <input type="date" bind:value={period.to} />
											</label>
											<label class="field">
												FTE %
												<input
													type="number"
													min="0"
													max="100"
													bind:value={period.ftePercent}
													required
													style="width: 6rem"
												/>
											</label>
											<button
												type="button"
												class="danger"
												onclick={() => editing?.periods.splice(i, 1)}
											>
												Remove
											</button>
										</div>
									{/each}
									<button
										type="button"
										onclick={() =>
											editing?.periods.push({ from: today, to: null, ftePercent: 100 })}
									>
										Add period
									</button>
								</fieldset>
								<div class="row">
									<button class="primary" type="submit" disabled={busy}>Save</button>
									<button type="button" onclick={() => (editing = null)}>Cancel</button>
								</div>
							</form>
						</td>
					</tr>
				{:else}
					<tr>
						<td>{p.name}</td>
						<td><span class="short-name">{p.shortName}</span></td>
						<td>
							{#if p.noBalancing}<span class="badge accent">No balancing</span>{:else}<span
									class="muted small"
								>
									Balanced
								</span>{/if}
						</td>
						<td>{currentFte(p.id)}</td>
						<td class="small">
							{#each data.fte.get(p.id) ?? [] as period, i (i)}<div>
									{periodText(period)}
								</div>{:else}<span class="muted">none</span>{/each}
						</td>
						<td class="small">{p.notes ?? ''}</td>
						<td>
							<div class="row">
								<button onclick={() => edit(p)} disabled={busy || editing !== null}>Edit</button>
								<button class="danger" onclick={() => remove(p)} disabled={busy}>Delete</button>
							</div>
						</td>
					</tr>
				{/if}
			{:else}
				<tr><td colspan="7" class="muted">No providers yet.</td></tr>
			{/each}
		</tbody>
	</table>
</div>

<h2>Add a provider</h2>
<form class="row card add" onsubmit={add}>
	<label class="field">Name <input bind:value={newName} required /></label>
	<label class="field">
		Short name <ShortNameInput bind:value={newShortName} />
	</label>
	<label class="field">Works from <input type="date" bind:value={newFrom} required /></label>
	<label class="field">
		FTE % <input type="number" min="0" max="100" bind:value={newFte} required style="width: 6rem" />
	</label>
	<label class="field grow">Notes <input bind:value={newNotes} /></label>
	<label class="row small check">
		<input type="checkbox" bind:checked={newNoBalancing} /> No balancing
	</label>
	<button class="primary" type="submit" disabled={busy}>Add</button>
</form>
<p class="muted small">
	For providers in the imported history, set "Works from" no later than the history start, so their
	share of past days is counted correctly.
</p>

<style>
	.edit {
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
	}

	fieldset {
		border: 1px solid var(--border);
		border-radius: var(--radius);
		display: flex;
		flex-direction: column;
		gap: 0.5rem;
		align-items: flex-start;
	}

	fieldset .row {
		align-items: flex-end;
	}

	tr.editing td {
		background: var(--accent-soft);
	}

	.grow {
		flex: 1;
		min-width: 16rem;
	}

	.add {
		align-items: flex-end;
		max-width: 800px;
	}
</style>
