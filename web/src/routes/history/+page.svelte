<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { api, call, messageOf, type Schemas } from '#lib/api/client.ts';
	import { monthName, monthRange, shortDate } from '#lib/dates.ts';
	import { coverageByMonth, fteGaps } from '#lib/history.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let csv = $state('');
	let fileName = $state('');
	let fileInput = $state<HTMLInputElement>();
	let busy = $state(false);
	let error = $state('');
	/** The last check (dry run) and the text it checked: Import is offered only for that same text. */
	let check = $state<{ text: string; result: Schemas['ImportResult'] } | null>(null);
	let imported = $state<Schemas['ImportResult'] | null>(null);

	const checked = $derived(check !== null && check.text === csv);
	const canImport = $derived(
		checked && check !== null && check.result.errors.length === 0 && check.result.rows > 0
	);

	const providerName = $derived(new Map(data.providers.map((p) => [p.id, p.name])));
	const facilityCode = $derived(new Map(data.facilities.map((f) => [f.id, f.code])));
	const months = $derived(
		coverageByMonth(data.months, data.facilities, data.closures, data.coverage)
	);
	const gaps = $derived(fteGaps(data.coverage, data.fte));
	const beforeStart = (m: { year: number; month: number }) =>
		data.historyStart !== null && monthRange(m.year, m.month).to < data.historyStart;

	async function pickFile(event: Event) {
		const file = (event.currentTarget as HTMLInputElement).files?.[0];
		if (!file) return;
		fileName = file.name;
		csv = await file.text();
	}

	async function send(dryRun: boolean) {
		busy = true;
		error = '';
		const text = csv;
		try {
			const result = await call(
				api.POST('/api/coverage/import', {
					params: { query: { dryRun } },
					body: text,
					bodySerializer: (body: string) => body,
					headers: { 'Content-Type': 'text/csv' }
				})
			);
			if (dryRun) {
				check = { text, result };
				imported = null;
			} else if (result.errors.length > 0) {
				check = { text, result }; // the data changed since the check
			} else {
				imported = result;
				check = null;
				csv = '';
				fileName = '';
				if (fileInput) fileInput.value = '';
				await invalidate('app:history');
			}
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	const SHOWN_ERRORS = 50;
	const SHOWN_MISSING = 40;
</script>

<!-- What an import does (or would do) to each month: rows added, and facility-days still without a provider. -->
{#snippet monthSummary(r: Schemas['ImportResult'])}
	{#if r.warnings.length > 0}
		<div class="notice small">
			<p>
				<strong>{r.warnings.length} warning{r.warnings.length === 1 ? '' : 's'}:</strong> a provider at
				two facilities on the same day that aren't covered together. Unusual, so check these are right;
				they are imported as they are.
			</p>
			<ul>
				{#each r.warnings.slice(0, SHOWN_ERRORS) as w, i (i)}
					<li>Line {w.line}: {w.message}</li>
				{/each}
			</ul>
			{#if r.warnings.length > SHOWN_ERRORS}
				<p>…and {r.warnings.length - SHOWN_ERRORS} more.</p>
			{/if}
		</div>
	{/if}
	<div class="table-scroll">
		<table class="small">
			<thead>
				<tr>
					<th>Month</th><th>History schedule</th><th class="num">Rows added</th><th>
						Still missing a provider
					</th>
				</tr>
			</thead>
			<tbody>
				{#each r.months as m (`${m.year}-${m.month}`)}
					<tr>
						<td>{monthName(m)}</td>
						<td>
							{#if m.scheduleId != null}
								<a href="/schedules/{m.scheduleId}">#{m.scheduleId}</a>
							{:else}
								<span class="muted">new</span>
							{/if}
						</td>
						<td class="num">{m.added}</td>
						<td>
							{#if m.missingDays.length === 0}
								<span class="badge ok">None</span>
							{:else}
								<details>
									<summary>
										<span class="badge warn">{m.missingDays.length}</span>
										facility-day{m.missingDays.length === 1 ? '' : 's'}
									</summary>
									<span class="small">
										{m.missingDays
											.slice(0, SHOWN_MISSING)
											.map(
												(d) =>
													`${shortDate(d.date)} ${facilityCode.get(d.facilityId) ?? `#${d.facilityId}`}`
											)
											.join(', ')}{m.missingDays.length > SHOWN_MISSING
											? `, …and ${m.missingDays.length - SHOWN_MISSING} more`
											: ''}.
									</span>
								</details>
							{/if}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{/snippet}

<svelte:head>
	<title>History · OnCall Scheduler</title>
</svelte:head>

<h1>History</h1>

<p class="muted">
	Balancing compares each provider with their fair share over the last 3 months (days and weekend
	days) and 12 months (holidays). Before the first schedule, import at least 12 months of past
	coverage, and enter the holidays and FTE periods for the same months.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

<section class="card">
	<h2>Import past coverage</h2>
	<p class="small">
		A CSV file with a header row naming the columns <code>date</code>, <code>facility</code> and
		<code>provider</code> (any order), then one row per facility and day. Facilities can be given by
		code or name, providers by short name or name; dates as <code>2026-03-14</code> or
		<code>3/14/2026</code>, for the current month or earlier.
	</p>
	<p class="small">
		Each month in the file becomes a <strong>History</strong> schedule, or adds to the one already there.
		History is a record of what happened: it isn't checked against the current rules, and it can be edited
		later (every change is audited). A month that has a published schedule can't take an import: move
		that schedule to history first.
	</p>
	<pre class="example">date,facility,provider
2026-01-01,NOR,ADA
2026-01-01,SOU,Dr Baker</pre>

	<div class="row">
		<label class="field">
			CSV file
			<input
				type="file"
				accept=".csv,text/csv,text/plain"
				onchange={pickFile}
				bind:this={fileInput}
			/>
		</label>
		{#if fileName}<span class="small muted">{fileName}</span>{/if}
	</div>
	<label class="field">
		Or paste the rows
		<textarea bind:value={csv} rows="8" spellcheck="false"></textarea>
	</label>

	<div class="row">
		<button onclick={() => send(true)} disabled={busy || !csv.trim()}>Check</button>
		<button class="primary" onclick={() => send(false)} disabled={busy || !canImport}>
			Import {canImport && check ? `${check.result.rows} rows` : ''}
		</button>
		<span class="small muted">
			Import is all or nothing. A row already in history is skipped; a different provider for a
			facility and day already in history is an error. A provider at two facilities on one day is a
			warning.
		</span>
	</div>

	{#if check && checked}
		{@const r = check.result}
		{#if r.errors.length === 0}
			<p class="ok" role="status">
				{r.rows} rows{#if r.from && r.to}, {shortDate(r.from)} to {shortDate(r.to)}{/if}, no
				problems found. Ready to import.
			</p>
			{@render monthSummary(r)}
		{:else}
			<div class="error" role="alert">
				<p>
					{r.errors.length} problem{r.errors.length === 1 ? '' : 's'} found, so nothing can be imported
					yet. Fix the file and check again.
				</p>
				<ul class="small">
					{#each r.errors.slice(0, SHOWN_ERRORS) as e, i (i)}
						<li>Line {e.line}: {e.message}</li>
					{/each}
				</ul>
				{#if r.errors.length > SHOWN_ERRORS}
					<p class="small">…and {r.errors.length - SHOWN_ERRORS} more.</p>
				{/if}
			</div>
		{/if}
	{:else if check}
		<p class="small muted">
			The text changed since the last check. Check it again before importing.
		</p>
	{/if}

	{#if imported}
		<p class="ok" role="status">
			Imported {imported.imported} rows{#if imported.from && imported.to}, {shortDate(
					imported.from
				)} to {shortDate(imported.to)}{/if}.
			{#if imported.historyStartSetTo}
				History now starts {shortDate(imported.historyStartSetTo)}.
			{/if}
		</p>
		{@render monthSummary(imported)}
	{/if}
</section>

<section class="card">
	<h2>Checks</h2>
	<ul class="checks">
		<li>
			{#if data.historyStart}
				<span class="badge ok">Set</span> History starts {shortDate(data.historyStart)}. Balancing
				windows never reach back before it.
			{:else}
				<span class="badge warn">Not set</span> History start date: the first import sets it to the first
				day of the earliest month imported.
			{/if}
		</li>
		<li>
			{#if data.holidays.length > 0}
				<span class="badge ok">{data.holidays.length}</span> holidays entered from
				{shortDate(data.range.from)} to {shortDate(data.range.to)}.
			{:else}
				<span class="badge warn">None</span> No holidays entered from {shortDate(data.range.from)} to
				{shortDate(data.range.to)}. Holiday balancing needs the past holidays too:
				<a href="/holidays">add them</a>.
			{/if}
		</li>
		{#if gaps.length === 0}
			<li>
				<span class="badge ok">OK</span> Every provider in this history has an FTE period for the days
				they worked.
			</li>
		{:else}
			{#each gaps as gap (gap.providerId)}
				<li>
					<span class="badge warn">FTE</span>
					{providerName.get(gap.providerId) ?? `Provider #${gap.providerId}`} worked {gap.days}
					day{gap.days === 1 ? '' : 's'} outside their FTE periods ({shortDate(
						gap.first
					)}{gap.first !== gap.last ? ` to ${shortDate(gap.last)}` : ''}). Balancing would count the
					work but give no share for it:
					<a href="/providers">extend their FTE periods</a>.
				</li>
			{/each}
		{/if}
	</ul>
</section>

<section class="card">
	<h2>Coverage by month</h2>
	<p class="small muted">
		Coverage of record: each month's history or published schedule. Missing days count as nobody
		working, which skews fair shares.
	</p>
	<div class="table-scroll">
		<table class="small">
			<thead>
				<tr>
					<th>Month</th><th class="num">Needed</th><th class="num">Covered</th><th class="num">
						Missing
					</th><th></th>
				</tr>
			</thead>
			<tbody>
				{#each months as m (`${m.year}-${m.month}`)}
					<tr class:muted={beforeStart(m)}>
						<td>{monthName(m)}</td>
						<td class="num">{m.needed}</td>
						<td class="num">{m.covered}</td>
						<td class="num">{m.missing}</td>
						<td>
							{#if beforeStart(m)}
								before history start
							{:else if m.needed === 0}
								—
							{:else if m.missing === 0}
								<span class="badge ok">Complete</span>
							{:else if m.covered === 0}
								<span class="badge bad">None</span>
							{:else}
								<span class="badge warn">Partial</span>
							{/if}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
</section>

<style>
	section {
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
		margin-bottom: 1.25rem;
		max-width: 900px;
	}

	h2 {
		margin: 0;
	}

	.example {
		background: #f6f7f9;
		border: 1px solid var(--border);
		border-radius: var(--radius);
		padding: 0.5rem 0.75rem;
		margin: 0;
		font-size: 0.85rem;
		width: fit-content;
	}

	textarea {
		font-family: ui-monospace, monospace;
		font-size: 0.85rem;
		width: 100%;
	}

	.row {
		align-items: flex-end;
	}

	.checks {
		list-style: none;
		padding: 0;
		margin: 0;
		display: flex;
		flex-direction: column;
		gap: 0.5rem;
	}

	p.ok {
		color: var(--ok);
		background: var(--ok-soft);
		border-radius: var(--radius);
		padding: 0.5rem 0.75rem;
		margin: 0;
	}

	.error p,
	.error ul,
	.notice p,
	.notice ul {
		margin: 0.25rem 0;
	}

	tr.muted td {
		color: var(--muted);
	}
</style>
