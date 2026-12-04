<script lang="ts">
	import type { SolveOutcome } from '#lib/api/client.ts';

	let { outcome }: { outcome: SolveOutcome } = $props();

	const seconds = $derived((outcome.wallMs / 1000).toFixed(1));
</script>

{#if outcome.status === 'Infeasible'}
	<div class="error" role="alert">
		<strong>No schedule is possible with the current hard rules.</strong>
		{#if outcome.conflicts.length > 0}
			Each group below can't all hold at once. Relax at least one rule in each group, then try
			again.
		{/if}
	</div>
	{#each outcome.conflicts as conflict, i (i)}
		<div class="card conflict">
			<p><strong>{conflict.summary}</strong></p>
			<ul>
				{#each conflict.items as item, j (j)}
					<li>{item.description}</li>
				{/each}
			</ul>
		</div>
	{/each}
	{#if outcome.structuralNote}<p class="muted small">
			Always in force: {outcome.structuralNote}
		</p>{/if}
{:else if outcome.status === 'Unknown'}
	<p class="notice">
		The solver ran out of time ({seconds} s) before finding any schedule. Try a longer time limit.
	</p>
{:else if outcome.status === 'Invalid'}
	<div class="error" role="alert">
		<strong>The month's data has problems:</strong>
		<ul>
			{#each outcome.errors as message, i (i)}<li>{message}</li>{/each}
		</ul>
	</div>
{/if}

<style>
	.conflict {
		margin-top: 0.75rem;
	}

	.conflict p {
		margin: 0 0 0.4rem;
	}

	ul {
		margin: 0.25rem 0 0;
		padding-left: 1.25rem;
	}
</style>
