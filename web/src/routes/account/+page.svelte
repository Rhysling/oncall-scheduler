<script lang="ts">
	import { api, call, messageOf } from '#lib/api/client.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let current = $state('');
	let next = $state('');
	let confirmNext = $state('');
	let error = $state('');
	let saved = $state(false);
	let busy = $state(false);

	async function changePassword(event: SubmitEvent) {
		event.preventDefault();
		error = '';
		saved = false;
		if (next !== confirmNext) {
			error = 'The new passwords don’t match.';
			return;
		}
		busy = true;
		try {
			await call(
				api.PUT('/api/auth/password', {
					body: { currentPassword: current, newPassword: next }
				})
			);
			current = next = confirmNext = '';
			saved = true;
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}
</script>

<svelte:head>
	<title>Your account · OnCall Scheduler</title>
</svelte:head>

<h1>Your account</h1>

{#if data.user}
	<p>
		<strong>{data.user.name}</strong>
		<span class="muted">· signs in as {data.user.username} ·</span>
		<span class="badge {data.isAdmin ? 'accent' : ''}">{data.user.role}</span>
	</p>
	{#if !data.isAdmin}
		<p class="notice">
			Your account doesn’t have access to the schedule yet. An administrator can change that.
		</p>
	{/if}
{/if}

<h2>Change your password</h2>
<form class="card" onsubmit={changePassword}>
	<label class="field">
		Current password
		<input type="password" bind:value={current} autocomplete="current-password" required />
	</label>
	<label class="field">
		New password
		<input type="password" bind:value={next} autocomplete="new-password" minlength="8" required />
	</label>
	<label class="field">
		New password again
		<input
			type="password"
			bind:value={confirmNext}
			autocomplete="new-password"
			minlength="8"
			required
		/>
	</label>
	<p class="muted small">
		At least 8 characters. Your other signed-in browsers will be signed out.
	</p>
	{#if error}<p class="error" role="alert">{error}</p>{/if}
	{#if saved}<p class="badge ok" role="status">Password changed.</p>{/if}
	<div>
		<button class="primary" type="submit" disabled={busy}>Change password</button>
	</div>
</form>

<style>
	form {
		max-width: 340px;
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
	}

	p.badge {
		align-self: flex-start;
	}
</style>
