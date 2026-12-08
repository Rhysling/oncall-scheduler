<script lang="ts">
	import { untrack } from 'svelte';
	import { api, call, messageOf } from '#lib/api/client.ts';
	import SectionTabs from '#lib/components/SectionTabs.svelte';
	import { shortDate } from '#lib/dates.ts';
	import {
		WEIGHT_GROUPS,
		WEIGHT_KEYS,
		sameWeights,
		weightProblem,
		type Weights
	} from '#lib/weights.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	// Working copies of the loaded values; `saved*` is what the server has, so unsaved changes can be shown
	// and undone. Copied once: this page updates them itself after each save.
	const initial = untrack(() => ({ weights: data.weights, start: data.historyStart }));
	let saved = $state<Weights>({ ...initial.weights });
	let form = $state<Weights>({ ...initial.weights });
	let savedStart = $state<string | null>(initial.start);
	let start = $state<string>(initial.start ?? '');

	let busy = $state(false);
	let error = $state('');
	let message = $state('');

	const problems = $derived(
		Object.fromEntries(WEIGHT_KEYS.map((k) => [k, weightProblem(form[k])]))
	);
	const valid = $derived(WEIGHT_KEYS.every((k) => problems[k] === null));
	const changed = $derived(!sameWeights(form, saved));
	const atDefaults = $derived(sameWeights(form, data.defaults));
	const startChanged = $derived((start || null) !== savedStart);

	async function run(action: () => Promise<void>, done: string) {
		busy = true;
		error = '';
		message = '';
		try {
			await action();
			message = done;
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	function saveWeights(event: SubmitEvent) {
		event.preventDefault();
		const body = { ...form };
		run(async () => {
			await call(api.PUT('/api/settings/weights', { body }));
			saved = body;
		}, 'Weights saved. They apply to schedules generated from now on, and to the score of every schedule you open.');
	}

	function saveStart(event: SubmitEvent) {
		event.preventDefault();
		const date = start || null;
		run(
			async () => {
				await call(api.PUT('/api/settings/history-start', { body: { date } }));
				savedStart = date;
			},
			date ? `History now starts ${shortDate(date)}.` : 'History start cleared.'
		);
	}
</script>

<svelte:head>
	<title>Settings · OnCall Scheduler</title>
</svelte:head>

<h1>Admin</h1>
<SectionTabs section="Admin" />

{#if error}<p class="error" role="alert">{error}</p>{/if}
{#if message}<p class="saved" role="status">{message}</p>{/if}

<form class="card" onsubmit={saveWeights}>
	<h2>Scoring weights</h2>
	<p class="small muted">
		A schedule’s score adds up what it costs against each rule; the solver looks for the lowest
		score. A higher weight makes a rule count for more against the others. 0 turns a rule off. Hard
		rules (Forbidden, Must, Cannot, Hard custom rules) are never traded off and have no weight.
	</p>

	{#each WEIGHT_GROUPS as group (group.title)}
		<fieldset>
			<legend>{group.title}</legend>
			{#if group.note}<p class="small muted note">{group.note}</p>{/if}
			{#each group.fields as field (field.key)}
				{@const problem = problems[field.key]}
				<div class="weight">
					<label class="field">
						{field.label}
						<span class="input">
							<input
								type="number"
								min="0"
								step="1"
								bind:value={form[field.key]}
								aria-invalid={problem !== null}
								style="width: 6rem"
							/>
							<span class="small muted">{field.unit}</span>
						</span>
					</label>
					<div class="small explain">
						{#if problem}
							<span class="bad-text">{problem}</span>
						{:else if form[field.key] === 0}
							<span class="badge warn">Off</span> This rule is not scored.
						{:else}
							{field.example(form[field.key])}
						{/if}
						<div class="muted">
							Default {data.defaults[field.key]}{#if form[field.key] !== saved[field.key]}
								· saved {saved[field.key]}{/if}
						</div>
					</div>
				</div>
			{/each}
		</fieldset>
	{/each}

	<div class="row">
		<button class="primary" type="submit" disabled={busy || !valid || !changed}>
			Save weights
		</button>
		<button type="button" disabled={busy || !changed} onclick={() => (form = { ...saved })}>
			Undo changes
		</button>
		<button
			type="button"
			disabled={busy || atDefaults}
			onclick={() => (form = { ...data.defaults })}
		>
			Reset to defaults
		</button>
		{#if changed}<span class="small muted">Unsaved changes.</span>{/if}
	</div>
</form>

<form class="card" onsubmit={saveStart}>
	<h2>History start</h2>
	<p class="small muted">
		The first day from which past coverage is complete. Balancing windows (3 and 12 months) never
		reach back before it, so months before record-keeping began don’t count as months in which
		nobody worked. Importing history sets it when it is empty. When cleared, it is taken from the
		earliest history on record.
	</p>
	<div class="row">
		<label class="field">
			History starts on
			<input type="date" bind:value={start} />
		</label>
		<button class="primary" type="submit" disabled={busy || !startChanged}>Save</button>
		<button type="button" disabled={busy || !start} onclick={() => (start = '')}>Clear</button>
		<span class="small muted">
			{savedStart ? `Saved: ${shortDate(savedStart)}.` : 'Not set.'}
			<a href="/history">Check coverage by month</a>
		</span>
	</div>
</form>

<style>
	form {
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
		margin-bottom: 1.25rem;
		max-width: 900px;
	}

	h2 {
		margin: 0;
	}

	fieldset {
		border: 1px solid var(--border);
		border-radius: var(--radius);
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
	}

	legend {
		font-weight: 600;
	}

	.note {
		margin: 0;
	}

	.weight {
		display: grid;
		grid-template-columns: 16rem 1fr;
		gap: 1rem;
		align-items: start;
	}

	.input {
		display: flex;
		align-items: center;
		gap: 0.5rem;
	}

	.explain {
		padding-top: 1.1rem;
	}

	/* Phones: the explanation goes under its field. */
	@media (max-width: 640px) {
		.weight {
			grid-template-columns: 1fr;
			gap: 0.25rem;
		}

		.explain {
			padding-top: 0;
		}
	}

	.bad-text {
		color: var(--danger);
	}

	.row {
		align-items: flex-end;
	}

	.saved {
		color: var(--ok);
		background: var(--ok-soft);
		border-radius: var(--radius);
		padding: 0.5rem 0.75rem;
		max-width: 900px;
	}
</style>
