<script lang="ts">
	import { goto } from '$app/navigation';
	import { page } from '$app/state';
	import { api, messageOf } from '#lib/api/client.ts';

	let username = $state('');
	let password = $state('');
	let error = $state('');
	let busy = $state(false);

	/** Only same-site paths, so a crafted ?next= can't send the user elsewhere. */
	function nextPath(): string {
		const next = page.url.searchParams.get('next') ?? '/';
		return next.startsWith('/') && !next.startsWith('//') ? next : '/';
	}

	async function login(event: SubmitEvent) {
		event.preventDefault();
		busy = true;
		error = '';
		try {
			const { response } = await api.POST('/api/auth/login', { body: { username, password } });
			if (response.status === 401) {
				error = 'The user name or password is wrong.';
				return;
			}
			if (!response.ok) {
				error = `Sign-in failed (${response.status}).`;
				return;
			}
			// Navigate and reload the session together; reloading first would bounce /login to /.
			await goto(nextPath(), { replaceState: true, invalidateAll: true });
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}
</script>

<svelte:head>
	<title>Sign in · OnCall Scheduler</title>
</svelte:head>

<form class="card" onsubmit={login}>
	<h1>OnCall Scheduler</h1>
	<label class="field">
		User name
		<!-- svelte-ignore a11y_autofocus -->
		<input bind:value={username} autocomplete="username" required autofocus />
	</label>
	<label class="field">
		Password
		<input type="password" bind:value={password} autocomplete="current-password" required />
	</label>
	{#if error}<p class="error" role="alert">{error}</p>{/if}
	<button class="primary" type="submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
</form>

<style>
	form {
		max-width: 340px;
		margin: 10vh auto 0;
		display: flex;
		flex-direction: column;
		gap: 0.9rem;
	}

	h1 {
		margin-bottom: 0.25rem;
	}
</style>
