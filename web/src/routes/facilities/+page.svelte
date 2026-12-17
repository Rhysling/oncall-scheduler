<script lang="ts">
	import { invalidate } from '$app/navigation';
	import CodeInput from '#lib/components/CodeInput.svelte';
	import { api, call, messageOf, type Facility } from '#lib/api/client.ts';
	import { closureDates, closureRuns, type ClosureRun } from '#lib/closures.ts';
	import { dayOfWeekLabel, shortDate } from '#lib/dates.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	type Draft = {
		name: string;
		code: string;
		activeFrom: string;
		activeTo: string;
		notes: string;
		coveredWithId: number | null;
		weekendWithId: number | null;
		weekendFallbackId: number | null;
	};
	const blank = (): Draft => ({
		name: '',
		code: '',
		activeFrom: '',
		activeTo: '',
		notes: '',
		coveredWithId: null,
		weekendWithId: null,
		weekendFallbackId: null
	});

	let error = $state('');
	let busy = $state(false);
	let adding = $state<Draft>(blank());
	let editing = $state<({ id: number } & Draft) | null>(null);
	let closure = $state({ facilityId: 0, date: '', through: '', reason: '' });

	const facilityName = $derived(new Map(data.facilities.map((f) => [f.id, f.name])));
	const runs = $derived(closureRuns(data.closures));

	function runText(r: ClosureRun): string {
		const from = `${dayOfWeekLabel(r.from)}, ${shortDate(r.from)}`;
		return r.from === r.through
			? from
			: `${from} – ${dayOfWeekLabel(r.through)}, ${shortDate(r.through)}`;
	}

	const toBody = (d: Draft) => ({
		name: d.name.trim(),
		code: d.code.trim(),
		activeFrom: d.activeFrom || null,
		activeTo: d.activeTo || null,
		notes: d.notes.trim() || null,
		coveredWithId: d.coveredWithId,
		weekendWithId: d.weekendWithId,
		weekendFallbackId: d.weekendWithId == null ? null : d.weekendFallbackId
	});

	/** Facilities this one may be covered with: not itself, not linked to another, and not already a host. */
	function hostChoices(selfId: number | null): Facility[] {
		return data.facilities.filter(
			(f) =>
				f.id !== selfId &&
				f.coveredWithId == null &&
				!data.facilities.some((o) => o.id !== selfId && o.coveredWithId === f.id)
		);
	}

	/** Whether another facility (not `selfId`) already names `id` for its weekend coverage. */
	const namedForWeekends = (id: number, selfId: number | null) =>
		data.facilities.some(
			(o) => o.id !== selfId && (o.weekendWithId === id || o.weekendFallbackId === id)
		);

	/**
	 * Facilities this one may be covered with on weekends: not itself, not covered with another on weekends itself,
	 * and not already named by another facility. It may be covered with another every day (its provider then takes
	 * this one only when covering it alone). The API checks the rest.
	 */
	function weekendWithChoices(selfId: number | null): Facility[] {
		return data.facilities.filter(
			(f) => f.id !== selfId && f.weekendWithId == null && !namedForWeekends(f.id, selfId)
		);
	}

	/**
	 * Weekend fallback choices: as above, but neither covered with another nor with one covered with it (its
	 * provider always takes this one), and not the first choice.
	 */
	function fallbackChoices(selfId: number | null, withId: number | null): Facility[] {
		return weekendWithChoices(selfId).filter(
			(f) =>
				f.id !== withId &&
				f.coveredWithId == null &&
				!data.facilities.some((o) => o.coveredWithId === f.id)
		);
	}

	function weekendText(f: Facility): string {
		if (f.weekendWithId == null) return '';
		const fallback = f.weekendFallbackId == null ? null : facilityName.get(f.weekendFallbackId);
		return `${facilityName.get(f.weekendWithId) ?? ''}${fallback ? `, else ${fallback}` : ''}`;
	}

	function activeText(f: Facility): string {
		if (f.activeFrom && f.activeTo) return `${shortDate(f.activeFrom)} – ${shortDate(f.activeTo)}`;
		if (f.activeFrom) return `from ${shortDate(f.activeFrom)}`;
		if (f.activeTo) return `until ${shortDate(f.activeTo)}`;
		return 'always';
	}

	/** Runs an API action, then reloads the page data; `afterReload` runs once the list shows the saved values. */
	async function run(action: () => Promise<unknown>, afterReload?: () => void) {
		busy = true;
		error = '';
		try {
			await action();
			await invalidate('app:facilities');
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
			await call(api.POST('/api/facilities', { body: toBody(adding) }));
			adding = blank();
		});
	}

	function edit(f: Facility) {
		editing = {
			id: f.id,
			name: f.name,
			code: f.code,
			activeFrom: f.activeFrom ?? '',
			activeTo: f.activeTo ?? '',
			notes: f.notes ?? '',
			coveredWithId: f.coveredWithId ?? null,
			weekendWithId: f.weekendWithId ?? null,
			weekendFallbackId: f.weekendFallbackId ?? null
		};
	}

	function save(event: SubmitEvent) {
		event.preventDefault();
		const e = editing;
		if (!e) return;
		run(
			async () => {
				await call(
					api.PUT('/api/facilities/{id}', { params: { path: { id: e.id } }, body: toBody(e) })
				);
			},
			() => (editing = null)
		);
	}

	function remove(f: Facility) {
		if (
			!confirm(
				`Delete ${f.name}? This is refused if it appears in any schedule or history; set an end date instead.`
			)
		)
			return;
		run(() => call(api.DELETE('/api/facilities/{id}', { params: { path: { id: f.id } } })));
	}

	function addClosure(event: SubmitEvent) {
		event.preventDefault();
		const c = { ...closure };
		run(async () => {
			const reason = c.reason.trim() || null;
			// One row per day; saving a day that is already closed just updates its reason.
			for (const date of closureDates(c.date, c.through))
				await call(
					api.PUT('/api/facilities/{id}/closures/{date}', {
						params: { path: { id: c.facilityId, date } },
						body: { reason }
					})
				);
			closure = { ...closure, date: '', through: '', reason: '' };
		});
	}

	function removeRun(r: ClosureRun) {
		const days = r.dates.length;
		if (days > 1 && !confirm(`Remove all ${days} days for ${facilityName.get(r.facilityId)}?`))
			return;
		run(async () => {
			for (const date of r.dates)
				await call(
					api.DELETE('/api/facilities/{id}/closures/{date}', {
						params: { path: { id: r.facilityId, date } }
					})
				);
		});
	}

	$effect(() => {
		if (!closure.facilityId && data.facilities.length > 0)
			closure.facilityId = data.facilities[0].id;
	});
</script>

<svelte:head>
	<title>Facilities · OnCall Scheduler</title>
</svelte:head>

<h1>Facilities</h1>
<p class="muted">
	Each facility needs one on-call provider every day it is open. A facility <em>covered with</em> another
	is covered by a no-balancing provider on their own, or otherwise by the provider covering the other
	facility, who then covers both that day.
</p>
<p class="muted">
	A facility <em>covered with</em> another <em>on weekends</em> (Fri–Sun), unless a no-balancing
	provider covers it, is covered by the other facility's provider too, on days that provider isn't
	already covering a second facility. If the other facility is closed, or its no-balancing provider
	can't cover this one, the
	<em>weekend fallback</em>'s provider covers it instead. Otherwise it has a provider of its own.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

<div class="table-scroll">
	<table class="sticky-first">
		<thead>
			<tr>
				<th>Name</th><th>Code</th><th>Open</th><th>Covered with</th><th>Weekends</th><th>
					Notes
				</th><th></th>
			</tr>
		</thead>
		<tbody>
			{#each data.facilities as f (f.id)}
				{#if editing?.id === f.id}
					<tr class="editing">
						<td colspan="7">
							<form class="stack" onsubmit={save}>
								<label class="field">Name <input bind:value={editing.name} required /></label>
								<label class="field">
									Code <CodeInput bind:value={editing.code} />
								</label>
								<label class="field">
									Opens <input type="date" bind:value={editing.activeFrom} />
								</label>
								<label class="field">
									Closes <input type="date" bind:value={editing.activeTo} />
								</label>
								<label class="field">
									Covered with
									<select bind:value={editing.coveredWithId}>
										<option value={null}>—</option>
										{#each hostChoices(editing.id) as h (h.id)}<option value={h.id}>
												{h.name}
											</option>{/each}
									</select>
								</label>
								<label class="field">
									Covered with on weekends
									<select bind:value={editing.weekendWithId}>
										<option value={null}>—</option>
										{#each weekendWithChoices(editing.id) as h (h.id)}<option value={h.id}>
												{h.name}
											</option>{/each}
									</select>
								</label>
								<label class="field">
									Weekend fallback
									<select
										bind:value={editing.weekendFallbackId}
										disabled={editing.weekendWithId == null}
									>
										<option value={null}>—</option>
										{#each fallbackChoices(editing.id, editing.weekendWithId) as h (h.id)}<option
												value={h.id}
											>
												{h.name}
											</option>{/each}
									</select>
								</label>
								<label class="field">Notes <input bind:value={editing.notes} /></label>
								<div class="row">
									<button class="primary" type="submit" disabled={busy}>Save</button>
									<button type="button" onclick={() => (editing = null)}>Cancel</button>
								</div>
							</form>
						</td>
					</tr>
				{:else}
					<tr>
						<td>{f.name}</td>
						<td><span class="code">{f.code}</span></td>
						<td>{activeText(f)}</td>
						<td>{f.coveredWithId == null ? '' : (facilityName.get(f.coveredWithId) ?? '')}</td>
						<td>{weekendText(f)}</td>
						<td class="small">{f.notes ?? ''}</td>
						<td>
							<div class="row">
								<button onclick={() => edit(f)} disabled={busy || editing !== null}>Edit</button>
								<button class="danger" onclick={() => remove(f)} disabled={busy}>Delete</button>
							</div>
						</td>
					</tr>
				{/if}
			{:else}
				<tr><td colspan="7" class="muted">No facilities yet.</td></tr>
			{/each}
		</tbody>
	</table>
</div>

<h2>Add a facility</h2>
<form class="row card form" onsubmit={add}>
	<label class="field">Name <input bind:value={adding.name} required /></label>
	<label class="field">
		Code <CodeInput bind:value={adding.code} />
	</label>
	<label class="field">Opens (optional) <input type="date" bind:value={adding.activeFrom} /></label>
	<label class="field">Closes (optional) <input type="date" bind:value={adding.activeTo} /></label>
	<label class="field">
		Covered with (optional)
		<select bind:value={adding.coveredWithId}>
			<option value={null}>—</option>
			{#each hostChoices(null) as h (h.id)}<option value={h.id}>{h.name}</option>{/each}
		</select>
	</label>
	<label class="field">
		Covered with on weekends (optional)
		<select bind:value={adding.weekendWithId}>
			<option value={null}>—</option>
			{#each weekendWithChoices(null) as h (h.id)}<option value={h.id}>{h.name}</option>{/each}
		</select>
	</label>
	<label class="field">
		Weekend fallback (optional)
		<select bind:value={adding.weekendFallbackId} disabled={adding.weekendWithId == null}>
			<option value={null}>—</option>
			{#each fallbackChoices(null, adding.weekendWithId) as h (h.id)}<option value={h.id}>
					{h.name}
				</option>{/each}
		</select>
	</label>
	<label class="field grow">Notes <input bind:value={adding.notes} /></label>
	<button class="primary" type="submit" disabled={busy}>Add</button>
</form>

<h2>Days without coverage</h2>
<p class="muted">
	Dates when a facility needs no on-call provider. Shown: {shortDate(data.range.from)} to {shortDate(
		data.range.to
	)}.
</p>

{#if data.facilities.length > 0}
	<form class="row card form" onsubmit={addClosure}>
		<label class="field">
			Facility
			<select bind:value={closure.facilityId}>
				{#each data.facilities as f (f.id)}<option value={f.id}>{f.name}</option>{/each}
			</select>
		</label>
		<label class="field">Date <input type="date" bind:value={closure.date} required /></label>
		<label class="field">
			Through (optional)
			<input type="date" bind:value={closure.through} min={closure.date || undefined} />
		</label>
		<label class="field grow">Reason <input bind:value={closure.reason} /></label>
		<button class="primary" type="submit" disabled={busy}>Add</button>
	</form>
{/if}

{#if runs.length > 0}
	<div class="table-scroll">
		<table class="closures">
			<thead>
				<tr><th>Dates</th><th>Facility</th><th>Reason</th><th></th></tr>
			</thead>
			<tbody>
				{#each runs as r (`${r.facilityId}|${r.from}`)}
					<tr>
						<td>{runText(r)}</td>
						<td>{facilityName.get(r.facilityId)}</td>
						<td>{r.reason ?? ''}</td>
						<td>
							<button class="danger" onclick={() => removeRun(r)} disabled={busy}>Remove</button>
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{/if}

<style>
	.form {
		align-items: flex-end;
	}

	.card.form {
		max-width: 900px;
	}

	.grow {
		flex: 1;
		min-width: 14rem;
	}

	/* The inline edit form: one field under another. */
	.stack {
		display: flex;
		flex-direction: column;
		gap: 0.6rem;
		max-width: 24rem;
	}

	tr.editing td {
		background: var(--accent-soft);
	}

	.closures {
		margin-top: 1rem;
	}
</style>
