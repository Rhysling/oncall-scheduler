<script lang="ts">
	import { invalidate } from '$app/navigation';
	import { api, call, describeError, messageOf, ApiError, type Snapshot } from '#lib/api/client.ts';
	import SectionTabs from '#lib/components/SectionTabs.svelte';
	import { formatSize } from '#lib/files.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let error = $state('');
	let notice = $state('');
	let busy = $state(false);
	let note = $state('');
	let uploadNote = $state('');
	let uploadInput = $state<HTMLInputElement>();
	let uploadFile = $state<File | null>(null);

	/** Taken is stored in UTC; shown in the browser's time zone. */
	const taken = (s: Snapshot) =>
		new Date(s.taken).toLocaleString(undefined, {
			year: 'numeric',
			month: 'short',
			day: 'numeric',
			hour: 'numeric',
			minute: '2-digit',
			second: '2-digit'
		});

	/** Runs an API action, then reloads the page's data. */
	async function run(action: () => Promise<string | void>) {
		busy = true;
		error = '';
		notice = '';
		try {
			notice = (await action()) ?? '';
			await invalidate('app:db');
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	function take(event: SubmitEvent) {
		event.preventDefault();
		run(async () => {
			const s = await call(api.POST('/api/db/snapshots', { body: { note: note.trim() } }));
			note = '';
			return `Saved snapshot ${s.id}.`;
		});
	}

	function upload(event: SubmitEvent) {
		event.preventDefault();
		const file = uploadFile;
		if (!file) return;
		run(async () => {
			const form = new FormData();
			form.append('file', file);
			form.append('note', uploadNote.trim());
			const response = await fetch('/api/db/snapshots/upload', { method: 'POST', body: form });
			const body = await response.json().catch(() => undefined);
			if (!response.ok) throw new ApiError(response.status, describeError(body, response));
			uploadNote = '';
			uploadFile = null;
			if (uploadInput) uploadInput.value = '';
			return `Saved ${file.name} as snapshot ${(body as Snapshot).id}. Restore it from the list to use it.`;
		});
	}

	function restore(s: Snapshot) {
		if (
			!confirm(
				`Restore snapshot ${s.id} (${taken(s)}: “${s.note}”)?\n\n` +
					'Everything in the scheduler (providers, facilities, preferences, rules, schedules, settings) ' +
					'goes back to how it was then. The current data is saved as a new snapshot first. ' +
					'Users and passwords are not affected.'
			)
		)
			return;
		run(async () => {
			const r = await call(
				api.POST('/api/db/snapshots/{id}/restore', { params: { path: { id: s.id } } })
			);
			return `Restored snapshot ${r.restoredId}. The data from before is in snapshot ${r.autoSnapshotId}.`;
		});
	}

	function remove(s: Snapshot) {
		if (!confirm(`Delete snapshot ${s.id} (${taken(s)}: “${s.note}”)? This cannot be undone.`))
			return;
		run(async () => {
			await call(api.DELETE('/api/db/snapshots/{id}', { params: { path: { id: s.id } } }));
			return `Deleted snapshot ${s.id}.`;
		});
	}
</script>

<svelte:head>
	<title>Db · OnCall Scheduler</title>
</svelte:head>

<h1>Admin</h1>
<SectionTabs section="Admin" />

<p class="muted">
	The scheduler’s data is in <strong>oncall.db</strong>. Users, passwords and the snapshots below
	are in <strong>admin.db</strong>, so restoring a snapshot never changes who can sign in. A
	snapshot is a copy of oncall.db. Restoring one replaces all scheduler data, after saving the
	current data as a new snapshot. A snapshot is also saved automatically before a schedule is
	published and before an update changes the database.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}
{#if notice}<p class="badge ok" role="status">{notice}</p>{/if}

<h2>Databases</h2>
<div class="table-scroll">
	<table>
		<thead>
			<tr><th>File</th><th>Holds</th><th class="num">Size</th><th></th></tr>
		</thead>
		<tbody>
			<tr>
				<td>oncall.db</td>
				<td>Scheduler data (schema version {data.info.onCallVersion})</td>
				<td class="num">{formatSize(data.info.onCallSize)}</td>
				<td><a href="/api/db/files/oncall.db" download>Download</a></td>
			</tr>
			<tr>
				<td>admin.db</td>
				<td>Users and snapshots</td>
				<td class="num">{formatSize(data.info.adminSize)}</td>
				<td><a href="/api/db/files/admin.db" download>Download</a></td>
			</tr>
		</tbody>
	</table>
</div>

<div class="forms">
	<section>
		<h2>Take a snapshot</h2>
		<form class="row card" onsubmit={take}>
			<label class="field grow">
				Note
				<input bind:value={note} placeholder="e.g. Before the 2027 import" required />
			</label>
			<button class="primary" type="submit" disabled={busy || !note.trim()}>Take snapshot</button>
		</form>
	</section>

	<section>
		<h2>Upload a snapshot</h2>
		<form class="row card" onsubmit={upload}>
			<label class="field">
				oncall.db file
				<input
					type="file"
					accept=".db,.sqlite,.sqlite3,application/vnd.sqlite3"
					bind:this={uploadInput}
					onchange={(e) => (uploadFile = e.currentTarget.files?.[0] ?? null)}
					required
				/>
			</label>
			<label class="field grow">
				Note <input bind:value={uploadNote} placeholder="Where it came from" required />
			</label>
			<button class="primary" type="submit" disabled={busy || !uploadFile || !uploadNote.trim()}>
				Upload
			</button>
		</form>
	</section>
</div>

<h2>Snapshots</h2>
<div class="table-scroll">
	<table>
		<thead>
			<tr><th class="num">Id</th><th>Taken</th><th>Note</th><th class="num">Size</th><th></th></tr>
		</thead>
		<tbody>
			{#each data.snapshots as s (s.id)}
				<tr>
					<td class="num">{s.id}</td>
					<td class="nowrap">{taken(s)}</td>
					<td>{s.note}</td>
					<td class="num nowrap">{formatSize(s.size)}</td>
					<td>
						<div class="row nowrap">
							<a href="/api/db/snapshots/{s.id}/file" download>Download</a>
							<button onclick={() => restore(s)} disabled={busy}>Restore</button>
							<button class="danger" onclick={() => remove(s)} disabled={busy}>Delete</button>
						</div>
					</td>
				</tr>
			{:else}
				<tr><td colspan="5" class="muted">No snapshots yet.</td></tr>
			{/each}
		</tbody>
	</table>
</div>

<style>
	h2 {
		margin-top: 1.5rem;
	}

	.forms {
		display: flex;
		gap: 1.5rem;
		flex-wrap: wrap;
	}

	.forms form {
		align-items: flex-end;
		min-width: min(420px, 100%);
	}

	.grow {
		flex: 1;
	}

	.nowrap {
		white-space: nowrap;
	}
</style>
