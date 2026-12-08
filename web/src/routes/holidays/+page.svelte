<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { api, call, messageOf, type Holiday } from '#lib/api/client.ts';
	import { dayOfWeekLabel, shortDate, weekday } from '#lib/dates.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let error = $state('');
	let busy = $state(false);
	let date = $state('');
	let name = $state('');

	const onWeekend = $derived(date !== '' && (weekday(date) === 0 || weekday(date) === 6));

	async function run(action: () => Promise<unknown>) {
		busy = true;
		error = '';
		try {
			await action();
			await invalidate('app:holidays');
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	function add(event: SubmitEvent) {
		event.preventDefault();
		run(async () => {
			await call(
				api.PUT('/api/holidays/{date}', { params: { path: { date } }, body: { name: name.trim() } })
			);
			date = '';
			name = '';
		});
	}

	function remove(h: Holiday) {
		run(() => call(api.DELETE('/api/holidays/{date}', { params: { path: { date: h.date } } })));
	}
</script>

<svelte:head>
	<title>Holidays {data.year} · OnCall Scheduler</title>
</svelte:head>

<div class="row heading">
	<a href="/holidays?year={data.year - 1}" aria-label="Previous year">‹</a>
	<h1>Holidays {data.year}</h1>
	<a href="/holidays?year={data.year + 1}" aria-label="Next year">›</a>
</div>

<p class="muted">
	Enter the date each holiday is observed. A holiday that falls on a Sunday is observed on Monday.
	Holidays are shared fairly over a rolling 12 months. A holiday observed on a Friday also counts as
	a weekend day.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

<div class="table-scroll">
	<table>
		<thead>
			<tr><th>Date</th><th>Holiday</th><th></th></tr>
		</thead>
		<tbody>
			{#each data.holidays as h (h.date)}
				<tr>
					<td>{dayOfWeekLabel(h.date)}, {shortDate(h.date)}</td>
					<td>{h.name}</td>
					<td><button class="danger" onclick={() => remove(h)} disabled={busy}>Remove</button></td>
				</tr>
			{:else}
				<tr><td colspan="3" class="muted">No holidays entered for {data.year}.</td></tr>
			{/each}
		</tbody>
	</table>
</div>

<h2>Add a holiday</h2>
<form class="row card add" onsubmit={add}>
	<label class="field">Observed date <input type="date" bind:value={date} required /></label>
	<label class="field grow">Name <input bind:value={name} required /></label>
	<button class="primary" type="submit" disabled={busy || onWeekend}>Add</button>
</form>
{#if onWeekend}<p class="error small">
		Holidays must be observed on a weekday. Enter the observed date instead.
	</p>{/if}

<style>
	.heading h1 {
		margin: 0;
	}

	.heading {
		margin-bottom: 1rem;
	}

	.heading a {
		font-size: 1.5rem;
		text-decoration: none;
		padding: 0 0.4rem;
	}

	.add {
		align-items: flex-end;
		max-width: 700px;
	}

	.grow {
		flex: 1;
	}
</style>
