<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { api, call, messageOf, type User, type UserRole } from '#lib/api/client.ts';
	import SectionTabs from '#lib/components/SectionTabs.svelte';
	import { formatPhone } from '#lib/phone.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const roles: UserRole[] = ['Admin', 'Provider'];

	type Fields = {
		username: string;
		name: string;
		email: string;
		cellPhone: string;
		role: UserRole;
		active: boolean;
	};

	const blank = (): Fields & { password: string } => ({
		username: '',
		name: '',
		email: '',
		cellPhone: '',
		role: 'Provider',
		active: true,
		password: ''
	});

	let error = $state('');
	let busy = $state(false);
	let adding = $state(blank());
	/** The user being edited, with working copies of their fields. */
	let editing = $state<(Fields & { id: number }) | null>(null);
	/** The user whose password is being set. */
	let settingPassword = $state<{ id: number; name: string; password: string } | null>(null);
	let notice = $state('');

	const body = (f: Fields) => ({
		username: f.username.trim(),
		name: f.name.trim(),
		email: f.email.trim() || null,
		cellPhone: f.cellPhone.trim() || null,
		role: f.role,
		active: f.active
	});

	/** Runs an API action, then reloads the list (and the session, in case it was your own account). */
	async function run(action: () => Promise<void>, afterReload?: () => void) {
		busy = true;
		error = '';
		notice = '';
		try {
			await action();
			await Promise.all([invalidate('app:users'), invalidate('app:session')]);
			afterReload?.();
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	function add(event: SubmitEvent) {
		event.preventDefault();
		const { password, ...fields } = adding;
		run(
			async () => {
				await call(api.POST('/api/users', { body: { ...body(fields), password } }));
			},
			() => (adding = blank())
		);
	}

	function edit(u: User) {
		settingPassword = null;
		editing = {
			id: u.id,
			username: u.username,
			name: u.name,
			email: u.email ?? '',
			cellPhone: formatPhone(u.cellPhone),
			role: u.role,
			active: u.active
		};
	}

	function save(event: SubmitEvent) {
		event.preventDefault();
		const e = editing;
		if (!e) return;
		run(
			async () => {
				await call(api.PUT('/api/users/{id}', { params: { path: { id: e.id } }, body: body(e) }));
			},
			() => (editing = null)
		);
	}

	function setPassword(event: SubmitEvent) {
		event.preventDefault();
		const p = settingPassword;
		if (!p) return;
		run(
			async () => {
				await call(
					api.PUT('/api/users/{id}/password', {
						params: { path: { id: p.id } },
						body: { password: p.password }
					})
				);
			},
			() => {
				settingPassword = null;
				notice = `Password set for ${p.name}.`;
			}
		);
	}
</script>

<svelte:head>
	<title>Users · OnCall Scheduler</title>
</svelte:head>

<h1>Admin</h1>
<SectionTabs section="Admin" />

<p class="muted">
	People who can sign in. An <strong>Admin</strong> can do everything; a <strong>Provider</strong>
	can sign in and change their own password, but has no other access yet. To take someone’s access away,
	make them inactive. Setting a user’s password signs them out everywhere. Email and cell phone are optional,
	and no two users can share one.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}
{#if notice}<p class="badge ok" role="status">{notice}</p>{/if}

<div class="table-scroll">
	<table class="sticky-first">
		<thead>
			<tr>
				<th>Name</th><th>User name</th><th>Email</th><th>Cell phone</th><th>Role</th><th>
					Status
				</th><th></th>
			</tr>
		</thead>
		<tbody>
			{#each data.users as u (u.id)}
				{#if editing?.id === u.id}
					<tr class="editing">
						<td colspan="7">
							<form class="row edit" onsubmit={save}>
								<label class="field">Name <input bind:value={editing.name} required /></label>
								<label class="field">
									User name <input bind:value={editing.username} autocomplete="off" required />
								</label>
								<label class="field">
									Email <input type="email" bind:value={editing.email} autocomplete="off" />
								</label>
								<label class="field">
									Cell phone <input type="tel" bind:value={editing.cellPhone} autocomplete="off" />
								</label>
								<label class="field">
									Role
									<select bind:value={editing.role}>
										{#each roles as r (r)}<option value={r}>{r}</option>{/each}
									</select>
								</label>
								<label class="row small check">
									<input type="checkbox" bind:checked={editing.active} /> Active
								</label>
								<button class="primary" type="submit" disabled={busy}>Save</button>
								<button type="button" onclick={() => (editing = null)}>Cancel</button>
							</form>
						</td>
					</tr>
				{:else}
					<tr class:inactive={!u.active}>
						<td>
							{u.name}
							{#if u.id === data.user?.id}<span class="muted small">(you)</span>{/if}
						</td>
						<td>{u.username}</td>
						<td>{u.email ?? ''}</td>
						<td class="nowrap">{formatPhone(u.cellPhone)}</td>
						<td><span class="badge {u.role === 'Admin' ? 'accent' : ''}">{u.role}</span></td>
						<td>
							{#if u.active}<span class="badge ok">Active</span>{:else}<span class="badge">
									Inactive
								</span>{/if}
						</td>
						<td>
							<div class="row">
								<button onclick={() => edit(u)} disabled={busy || editing !== null}>Edit</button>
								<button
									onclick={() => {
										editing = null;
										settingPassword = { id: u.id, name: u.name, password: '' };
									}}
									disabled={busy}
								>
									Set password
								</button>
							</div>
						</td>
					</tr>
					{#if settingPassword?.id === u.id}
						<tr class="editing">
							<td colspan="7">
								<form class="row edit" onsubmit={setPassword}>
									<label class="field">
										New password for {u.name}
										<input
											type="password"
											bind:value={settingPassword.password}
											autocomplete="new-password"
											minlength="8"
											required
										/>
									</label>
									<button class="primary" type="submit" disabled={busy}>Set password</button>
									<button type="button" onclick={() => (settingPassword = null)}>Cancel</button>
									<span class="muted small">
										At least 8 characters. Signs {u.name} out everywhere.
									</span>
								</form>
							</td>
						</tr>
					{/if}
				{/if}
			{:else}
				<tr><td colspan="7" class="muted">No users yet.</td></tr>
			{/each}
		</tbody>
	</table>
</div>

<h2>Add a user</h2>
<form class="row card add" onsubmit={add}>
	<label class="field">Name <input bind:value={adding.name} required /></label>
	<label class="field">
		User name <input bind:value={adding.username} autocomplete="off" required />
	</label>
	<label class="field">
		Email <input type="email" bind:value={adding.email} autocomplete="off" />
	</label>
	<label class="field">
		Cell phone <input type="tel" bind:value={adding.cellPhone} autocomplete="off" />
	</label>
	<label class="field">
		Role
		<select bind:value={adding.role}>
			{#each roles as r (r)}<option value={r}>{r}</option>{/each}
		</select>
	</label>
	<label class="field">
		Password
		<input
			type="password"
			bind:value={adding.password}
			autocomplete="new-password"
			minlength="8"
			required
		/>
	</label>
	<button class="primary" type="submit" disabled={busy}>Add</button>
</form>

<style>
	.edit {
		align-items: flex-end;
	}

	tr.editing td {
		background: var(--accent-soft);
	}

	tr.inactive td {
		color: var(--muted);
	}

	.nowrap {
		white-space: nowrap;
	}

	.add {
		align-items: flex-end;
		max-width: 1000px;
	}
</style>
