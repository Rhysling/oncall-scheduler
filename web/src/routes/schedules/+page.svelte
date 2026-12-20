<script lang="ts">
	import { goto, invalidate } from '$app/navigation';
	import { api, call, messageOf, type SolveOutcome } from '#lib/api/client.ts';
	import SolveOutcomeView from '#lib/components/SolveOutcomeView.svelte';
	import { addMonths, formatYearMonth, monthName, type YearMonth } from '#lib/dates.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let timeLimit = $state(30);
	let solving = $state(false);
	let elapsed = $state(0);
	let outcome = $state<SolveOutcome | null>(null);
	let error = $state('');
	// The month range for the print view: the six months up to the one shown, until changed.
	let printFrom = $derived(formatYearMonth(addMonths(data.ym, -5)));
	let printTo = $derived(formatYearMonth(data.ym));

	const published = $derived(data.schedules.find((s) => s.status === 'Published'));
	/** A month recorded as history is done: no new drafts. */
	const history = $derived(data.schedules.find((s) => s.status === 'History'));

	function monthHref(ym: YearMonth) {
		return `/schedules?month=${formatYearMonth(ym)}`;
	}

	function pickMonth(event: Event) {
		const value = (event.currentTarget as HTMLInputElement).value;
		if (value) goto(`/schedules?month=${value}`);
	}

	async function generate() {
		solving = true;
		error = '';
		outcome = null;
		elapsed = 0;
		const timer = setInterval(() => elapsed++, 1000);
		try {
			const result = await call(
				api.POST('/api/schedules/generate', {
					body: { year: data.ym.year, month: data.ym.month, timeLimitSeconds: timeLimit }
				})
			);
			if (result.scheduleId != null) await goto(`/schedules/${result.scheduleId}`);
			else {
				outcome = result;
				await invalidate('app:schedules');
			}
		} catch (e) {
			error = messageOf(e);
		} finally {
			clearInterval(timer);
			solving = false;
		}
	}

	function when(iso: string) {
		return new Date(iso).toLocaleString();
	}
</script>

<svelte:head>
	<title>{monthName(data.ym)} · Schedules</title>
</svelte:head>

<div class="row heading">
	<a href={monthHref(addMonths(data.ym, -1))} aria-label="Previous month">‹</a>
	<h1>{monthName(data.ym)}</h1>
	<a href={monthHref(addMonths(data.ym, 1))} aria-label="Next month">›</a>
	<label class="visually-hidden" for="month">Go to month</label>
	<input id="month" type="month" value={formatYearMonth(data.ym)} onchange={pickMonth} />
</div>

<section class="card">
	<div class="row">
		<button class="primary" onclick={generate} disabled={solving || history !== undefined || published !== undefined}>
			{solving ? `Solving… ${elapsed} s` : 'Generate a draft'}
		</button>
		<label class="row small muted">
			Time limit
			<input
				type="number"
				min="1"
				max="120"
				bind:value={timeLimit}
				style="width: 5rem"
				disabled={solving}
			/>
			seconds
		</label>
	</div>
	<p class="muted small">
		Uses the current providers, preferences, rules and history. Drafts can be edited, re-solved and
		compared before one is published.
		{#if published}
			This month already has a published schedule, so it can't get a new draft. Edit
			<a href="/schedules/{published.id}">the published schedule</a> instead. Older drafts are read-only
			and can be deleted.
		{/if}
		{#if history}
			This month is recorded as history, so it can't get a new draft. Edit
			<a href="/schedules/{history.id}">the Calendar</a> instead.
		{/if}
	</p>
	{#if error}<p class="error" role="alert">{error}</p>{/if}
	{#if outcome}<SolveOutcomeView {outcome} />{/if}
</section>

<h2>Schedules</h2>
{#if data.schedules.length === 0}
	<p class="muted">No schedules for this month yet.</p>
{:else}
	<div class="table-scroll">
		<table class="sticky-first sticky-last">
			<thead>
				<tr>
					<th>Name</th><th>Status</th><th>Created</th><th>Published</th><th>To history</th><th></th>
				</tr>
			</thead>
			<tbody>
				{#each data.schedules as s (s.id)}
					<tr>
						<td>
							<a href="/schedules/{s.id}">
								{s.name ?? `${s.status === 'History' ? 'Calendar' : 'Schedule'} #${s.id}`}
							</a>
						</td>
						<td>
							<span
								class="badge"
								class:ok={s.status === 'Published'}
								class:accent={s.status === 'History'}
							>
								{s.status}
							</span>
						</td>
						<td>{when(s.createdAt)}</td>
						<td>{s.publishedAt ? when(s.publishedAt) : ''}</td>
						<td>{s.historyAt ? when(s.historyAt) : ''}</td>
						<td>
							<div class="views">
								<a href="/schedules/print?id={s.id}" target="_blank" rel="noopener">
									<span class="long">Print view</span><span class="short">Cal</span>
								</a>
								<a href="/schedules/{s.id}/list">
									<span class="long">List view</span><span class="short">List</span>
								</a>
							</div>
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{/if}

<h2>Print several months</h2>
<form class="row card" action="/schedules/print" target="_blank" rel="noopener">
	<label class="row">
		From <input type="month" name="from" required bind:value={printFrom} />
	</label>
	<label class="row">
		To <input type="month" name="to" required bind:value={printTo} min={printFrom} />
	</label>
	<button type="submit">Open print view</button>
	<span class="muted small">
		The published schedule or Calendar of each month, one page per month. Drafts are left out.
	</span>
</form>

{#if data.runs.length > 0}
	<h2>Solver runs</h2>
	<div class="table-scroll">
		<table class="small">
			<thead>
				<tr>
					<th>Started</th><th>Result</th><th class="num">Score</th><th class="num">Time</th><th>
						Schedule
					</th>
				</tr>
			</thead>
			<tbody>
				{#each data.runs as run (run.id)}
					<tr>
						<td>{when(run.startedAt)}</td>
						<td>
							<span
								class="badge"
								class:ok={run.status === 'Optimal'}
								class:warn={run.status === 'Feasible' || run.status === 'Unknown'}
								class:bad={run.status === 'Infeasible' || run.status === 'Invalid'}
							>
								{run.status === 'Optimal'
									? 'Best possible'
									: run.status === 'Feasible'
										? 'Good (time limit)'
										: run.status}
							</span>
						</td>
						<td class="num">{run.objective ?? ''}</td>
						<td class="num">{(run.wallMs / 1000).toFixed(1)} s</td>
						<td>
							{#if run.scheduleId}<a href="/schedules/{run.scheduleId}">#{run.scheduleId}</a>{/if}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{/if}

<style>
	.heading {
		margin-bottom: 1rem;
	}

	.heading h1 {
		margin: 0;
		min-width: 11rem;
		text-align: center;
	}

	.heading a {
		font-size: 1.5rem;
		text-decoration: none;
		padding: 0 0.4rem;
	}

	.heading input {
		margin-left: 1rem;
	}

	section p {
		margin: 0.75rem 0 0;
	}

	/* A schedule's read-only views. Phones get the short labels; the hidden one isn't read out either. */
	.views {
		display: flex;
		flex-wrap: wrap;
		gap: 0.25rem 0.75rem;
		white-space: nowrap;
	}

	.views .short {
		display: none;
	}

	@media (max-width: 640px) {
		.views .long {
			display: none;
		}

		.views .short {
			display: inline;
		}
	}
</style>
