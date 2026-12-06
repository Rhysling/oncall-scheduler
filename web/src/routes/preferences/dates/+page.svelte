<script lang="ts">
	import { goto, invalidate } from '$app/navigation';
	import { api, call, messageOf } from '#lib/api/client.ts';
	import PreferenceTabs from '#lib/components/PreferenceTabs.svelte';
	import {
		addMonths,
		dayLabel,
		formatYearMonth,
		isWeekend,
		monthDays,
		monthName,
		shortDate
	} from '#lib/dates.ts';
	import { DATE_LEVELS, dateLevelLabel, weeklyRuleFor } from '#lib/preferences.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const key = (providerId: number, date: string) => `${providerId}|${date}`;

	/** Entered preferences, keyed provider|date; edits update it in place so the grid keeps its scroll. */
	let entries = $derived(
		new Map(data.preferences.map((p) => [key(p.providerId, p.date), p.value]))
	);

	let error = $state('');
	let busy = $state(false);
	let gridVersion = $state(0); // bumped to redraw the selects after a failed edit

	const days = $derived(monthDays(data.ym.year, data.ym.month));
	/**
	 * Grid columns, left to right by short name (the headings show short names). A provider not
	 * active on any day of the month has no column.
	 */
	const columns = $derived(
		data.providers
			.filter((p) => days.some((d) => isActive(p.id, d)))
			.sort((a, b) => a.shortName.localeCompare(b.shortName))
	);
	const holidays = $derived(new Map(data.holidays.map((h) => [h.date, h.name])));

	/** True when the provider has FTE above 0 on the date (no FTE periods at all means always active). */
	function isActive(providerId: number, date: string): boolean {
		const periods = data.fte.get(providerId) ?? [];
		return (
			periods.length === 0 ||
			periods.some((p) => p.ftePercent > 0 && p.from <= date && (!p.to || p.to >= date))
		);
	}

	function ruleText(providerId: number, date: string): string | null {
		const rule = weeklyRuleFor(data.rules, providerId, date);
		return rule ? dateLevelLabel(rule.preference!) : null;
	}

	/** The preference the solver will use: the entry, else the weekly rule, else Neutral. */
	function effective(providerId: number, date: string): number {
		return (
			entries.get(key(providerId, date)) ??
			weeklyRuleFor(data.rules, providerId, date)?.preference ??
			0
		);
	}

	const levelClass = (v: number) => (v < 0 ? `neg${-v}` : v > 0 ? `pos${v}` : 'neutral');

	/** Effective preferences (entries and weekly rules) per provider this month, for the totals rows. */
	const totals = $derived.by(() => {
		const map = new Map<
			number,
			{ forbidden: number; avoid: number; prefer: number; must: number }
		>();
		for (const p of data.providers) {
			const t = { forbidden: 0, avoid: 0, prefer: 0, must: 0 };
			for (const d of days) {
				const v = effective(p.id, d);
				if (v === -3) t.forbidden++;
				else if (v < 0) t.avoid++;
				else if (v === 3) t.must++;
				else if (v > 0) t.prefer++;
			}
			map.set(p.id, t);
		}
		return map;
	});

	async function save(providerId: number, date: string, value: number | null) {
		const path = { params: { path: { providerId, date } } };
		if (value == null) await call(api.DELETE('/api/preferences/dates/{providerId}/{date}', path));
		else
			await call(
				api.PUT('/api/preferences/dates/{providerId}/{date}', { ...path, body: { value } })
			);
		const next = new Map(entries);
		if (value == null) next.delete(key(providerId, date));
		else next.set(key(providerId, date), value);
		entries = next;
	}

	async function run(action: () => Promise<void>) {
		busy = true;
		error = '';
		try {
			await action();
		} catch (e) {
			error = messageOf(e);
			gridVersion++;
		} finally {
			busy = false;
		}
	}

	function setCell(providerId: number, date: string, raw: string) {
		run(() => save(providerId, date, raw === '' ? null : Number(raw)));
	}

	// The range form: the usual way to enter vacations and meetings.
	let rangeProvider = $state('');
	let rangeFrom = $state('');
	let rangeTo = $state('');
	let rangeValue = $state('-3');
	let rangeWeekdaysOnly = $state(false);
	let rangeDone = $state('');

	/** Every date from `from` through `to`, at most a year. */
	function datesBetween(from: string, to: string): string[] {
		const out: string[] = [];
		const d = new Date(`${from}T00:00:00Z`);
		const end = new Date(`${to}T00:00:00Z`);
		while (d <= end && out.length <= 366) {
			out.push(d.toISOString().slice(0, 10));
			d.setUTCDate(d.getUTCDate() + 1);
		}
		return out;
	}

	const rangeDates = $derived(
		rangeFrom && rangeTo && rangeFrom <= rangeTo
			? datesBetween(rangeFrom, rangeTo).filter((d) => !rangeWeekdaysOnly || !isWeekend(d))
			: []
	);

	function applyRange(event: SubmitEvent) {
		event.preventDefault();
		if (rangeDates.length > 366) {
			error = 'Enter a range of a year or less.';
			return;
		}
		const providerId = Number(rangeProvider);
		const value = rangeValue === '' ? null : Number(rangeValue);
		rangeDone = '';
		run(async () => {
			for (const d of rangeDates) await save(providerId, d, value);
			const name = data.providers.find((p) => p.id === providerId)?.name;
			rangeDone = `${value == null ? 'Cleared' : dateLevelLabel(value)}: ${name}, ${rangeDates.length} day${rangeDates.length === 1 ? '' : 's'} (${shortDate(rangeDates[0])} – ${shortDate(rangeDates[rangeDates.length - 1])}).`;
			await invalidate('app:date-preferences');
		});
	}

	/**
	 * Caps the grid's scroll box so, with the page scrolled to the top, it ends just above the
	 * bottom of the viewport. Re-measured when the window or anything above the grid changes size.
	 */
	function fitToViewport(el: HTMLElement) {
		const fit = () => {
			const top = el.getBoundingClientRect().top + window.scrollY;
			const margin = 16;
			el.style.maxHeight = `${Math.max(240, window.innerHeight - top - margin)}px`;
		};
		fit();
		const observer = new ResizeObserver(fit);
		observer.observe(document.body);
		window.addEventListener('resize', fit);
		return () => {
			observer.disconnect();
			window.removeEventListener('resize', fit);
		};
	}

	function goMonth(n: number) {
		goto(`/preferences/dates?month=${formatYearMonth(addMonths(data.ym, n))}`);
	}
</script>

<svelte:head>
	<title>Date preferences · {monthName(data.ym)} · OnCall Scheduler</title>
</svelte:head>

<h1>Preferences</h1>
<PreferenceTabs />

<div class="row heading">
	<button class="link nav" onclick={() => goMonth(-1)} aria-label="Previous month">‹</button>
	<h2>{monthName(data.ym)}</h2>
	<button class="link nav" onclick={() => goMonth(1)} aria-label="Next month">›</button>
</div>

<p class="muted small">
	Forbidden and Must are hard rules; the others are weighed against fairness. A date with no entry
	uses the provider’s weekly rule, if any, shown in italics (hover for details). Choosing Neutral on
	such a date overrides the rule for that date only.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

<form class="card range" onsubmit={applyRange}>
	<strong>Set a range of dates</strong>
	<div class="row fields">
		<label class="field">
			Provider
			<select bind:value={rangeProvider} required>
				<option value="" disabled>Choose…</option>
				{#each data.providers as p (p.id)}<option value={String(p.id)}>{p.name}</option>{/each}
			</select>
		</label>
		<label class="field">From <input type="date" bind:value={rangeFrom} required /></label>
		<label class="field">
			Through <input type="date" bind:value={rangeTo} min={rangeFrom} required />
		</label>
		<label class="field">
			Preference
			<select bind:value={rangeValue}>
				{#each DATE_LEVELS as l (l.value)}<option value={String(l.value)}>{l.label}</option>{/each}
				<option value="">Clear (no entry)</option>
			</select>
		</label>
		<label class="row small check">
			<input type="checkbox" bind:checked={rangeWeekdaysOnly} /> Mon–Thu only
		</label>
		<button class="primary" type="submit" disabled={busy || rangeDates.length === 0}>
			Apply to {rangeDates.length} day{rangeDates.length === 1 ? '' : 's'}
		</button>
	</div>
	{#if rangeDone}<p class="small ok">{rangeDone}</p>{/if}
</form>

{#if data.providers.length === 0}
	<p class="muted">Add providers first.</p>
{:else if columns.length === 0}
	<p class="muted">No provider is active in {monthName(data.ym)}.</p>
{:else}
	<div class="grid-wrap" {@attach fitToViewport}>
		{#key gridVersion}
			<table class="grid">
				<thead>
					<tr>
						<th class="pin">Day</th>
						{#each columns as p (p.id)}
							<th title={p.name}><span class="short-name">{p.shortName}</span></th>
						{/each}
					</tr>
				</thead>
				<tbody>
					{#each days as date (date)}
						<tr class:weekend={isWeekend(date)} class:holiday={holidays.has(date)}>
							<th scope="row" class="day pin" title={holidays.get(date)}>
								{dayLabel(date)}
								{#if holidays.has(date)}<span class="hol">H</span>{/if}
							</th>
							{#each columns as p (p.id)}
								{@const entered = entries.get(key(p.id, date))}
								{@const rule = entered == null ? ruleText(p.id, date) : null}
								{@const active = isActive(p.id, date)}
								<td class:inactive={!active} title={active ? undefined : 'Not active (FTE 0)'}>
									<select
										class={levelClass(effective(p.id, date))}
										class:inherited={rule != null}
										title={rule != null ? `${rule} (weekly rule)` : undefined}
										aria-label="{p.name}, {shortDate(date)}"
										value={entered == null ? '' : String(entered)}
										disabled={busy}
										onchange={(e) => setCell(p.id, date, e.currentTarget.value)}
									>
										<option value="">{rule ?? ''}</option>
										{#each DATE_LEVELS as l (l.value)}
											<option value={String(l.value)} title={l.hint}>{l.label}</option>
										{/each}
									</select>
								</td>
							{/each}
						</tr>
					{/each}
				</tbody>
				<tfoot>
					{#each [['forbidden', 'Forbidden'], ['avoid', 'Avoid'], ['prefer', 'Prefer'], ['must', 'Must']] as const as [k, label] (k)}
						<tr>
							<th scope="row" class="small pin">{label}</th>
							{#each columns as p (p.id)}
								<td class="num small">{totals.get(p.id)?.[k] || ''}</td>
							{/each}
						</tr>
					{/each}
				</tfoot>
			</table>
		{/key}
	</div>
	<p class="muted small">
		Hover a column heading for the provider’s name. Weekend rows (Fri–Sun) are shaded; holidays are
		marked H. Hatched cells are dates the provider is not active.
	</p>
{/if}

<style>
	.heading {
		margin-bottom: 0.5rem;
	}

	.heading h2 {
		margin: 0;
		min-width: 10rem;
		text-align: center;
	}

	.nav {
		font-size: 1.5rem;
		text-decoration: none;
		padding: 0 0.4rem;
	}

	.range {
		margin-bottom: 1rem;
		max-width: 1000px;
	}

	.range .fields {
		align-items: flex-end;
		margin-top: 0.5rem;
	}

	.check {
		padding-bottom: 0.4rem;
	}

	.ok {
		color: var(--ok);
		margin: 0.5rem 0 0;
	}

	/* The scroll box: its height is set by fitToViewport. It may run past the page's 1400px cap,
	   up to the window's right edge (less the page padding and a scrollbar). */
	.grid-wrap {
		overflow: auto;
		max-width: calc(100vw - 2.5rem - 17px);
		width: fit-content;
		border: 1px solid var(--border);
	}

	/* Separate borders, drawn right and bottom only, so pinned cells keep theirs while scrolling
	   (collapsed borders belong to the table and scroll away). The wrapper draws the outer edge. */
	.grid {
		border-collapse: separate;
		border-spacing: 0;
	}

	.grid th,
	.grid td {
		padding: 0.15rem 0.25rem;
		border: none;
		border-right: 1px solid var(--border);
		border-bottom: 1px solid var(--border);
	}

	/* :global so Svelte keeps these structural selectors (it pruned the scoped versions). */
	.grid :global(tr > :last-child) {
		border-right: none;
	}

	.grid :global(tfoot tr:last-child > *) {
		border-bottom: none;
	}

	/* Pinned header row and day column; the corner cell sits above both. */
	.grid thead th {
		text-align: center;
		position: sticky;
		top: 0;
		z-index: 2;
	}

	.grid .pin {
		position: sticky;
		left: 0;
		z-index: 1;
	}

	.grid thead .pin {
		z-index: 3;
	}

	.grid .day {
		white-space: nowrap;
		font-weight: 500;
		background: var(--surface);
	}

	.grid tr.weekend > * {
		background: var(--weekend);
	}

	.grid tr.holiday > * {
		background: var(--holiday);
	}

	.hol {
		color: var(--warn);
		font-size: 0.75rem;
		font-weight: 700;
		margin-left: 0.2rem;
	}

	.grid td.inactive {
		background: repeating-linear-gradient(
			-45deg,
			#eceef1,
			#eceef1 5px,
			#d5d9df 5px,
			#d5d9df 10px
		) !important;
	}

	/* Let the hatching show through a cell with no preference. */
	.grid td.inactive select.neutral {
		background: transparent;
	}

	.grid select {
		width: 7rem;
		padding: 0.1rem 0.2rem;
		font-size: 0.8rem;
		color: var(--muted);
	}

	.grid select.inherited {
		font-style: italic;
	}

	.grid select.neg3 {
		background: #f6c9c4;
		color: var(--danger);
		font-weight: 600;
	}

	.grid select.neg2 {
		background: #fbdcd8;
		color: var(--danger);
	}

	.grid select.neg1 {
		background: var(--danger-soft);
		color: var(--danger);
	}

	.grid select.pos1 {
		background: var(--ok-soft);
		color: var(--ok);
	}

	.grid select.pos2 {
		background: #cdebd9;
		color: var(--ok);
	}

	.grid select.pos3 {
		background: #b3e0c4;
		color: var(--ok);
		font-weight: 600;
	}

	tfoot th,
	tfoot td {
		background: #eef0f3;
	}
</style>
