<script lang="ts">
	import { goto, invalidate } from '$app/navigation';
	import { api, call, messageOf, type ScheduleDetail, type SolveOutcome } from '#lib/api/client.ts';
	import SolveOutcomeView from '#lib/components/SolveOutcomeView.svelte';
	import { phone } from '#lib/viewport.ts';
	import { ruleLabel } from '#lib/rules.ts';
	import { partnersOf, viaPartner } from '#lib/partners.ts';
	import {
		dayLabel,
		formatYearMonth,
		isWeekend,
		monthDays,
		monthName,
		shortDate
	} from '#lib/dates.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	/**
	 * Caps the grid's height so it ends at the bottom of the window when the page is scrolled to the
	 * top, keeping its horizontal scroll bar in view. Measured from where the grid starts, so notices
	 * above it (solve outcome, re-solve reason) are allowed for; re-measured when anything resizes.
	 */
	function fitToWindow(node: HTMLElement) {
		const fit = () => {
			const top = node.getBoundingClientRect().top + window.scrollY;
			const room = window.innerHeight - top - 16;
			node.style.maxHeight = `${Math.max(room, 320)}px`;
		};
		fit();
		const observer = new ResizeObserver(fit);
		observer.observe(document.body);
		window.addEventListener('resize', fit);
		return {
			destroy() {
				observer.disconnect();
				window.removeEventListener('resize', fit);
			}
		};
	}

	// The schedule as last returned by the API; every edit replaces it with the re-scored version.
	let detail: ScheduleDetail = $derived(data.detail);
	const schedule = $derived(detail.schedule);
	const ym = $derived({ year: schedule.year, month: schedule.month });
	const isPublished = $derived(schedule.status === 'Published');
	/** A record of past coverage: not scored against the current rules, no pins, no re-solve. */
	const isHistory = $derived(schedule.status === 'History');
	/** A history month is shown as a "Calendar"; a draft or published month as a "schedule". */
	const Noun = $derived(isHistory ? 'Calendar' : 'Schedule');
	const defaultName = $derived(`${Noun} #${schedule.id}`);
	/** Published or history: the month's schedule of record, and every change is audited. */
	const isOfRecord = $derived(schedule.status !== 'Draft');
	/** A draft left over in a month that has since been published: read-only, can only be deleted. */
	const frozen = $derived(detail.supersededById != null);
	/** The current month or earlier: a published schedule for it can be moved to history. */
	const canMoveToHistory = $derived.by(() => {
		const now = new Date();
		return isPublished && ym.year * 12 + ym.month <= now.getFullYear() * 12 + now.getMonth() + 1;
	});
	/** No costs for a history schedule: it isn't scored. */
	const costs = $derived(detail.evaluation?.costs ?? []);
	/** Facility-days of a history schedule that needed coverage but have no provider. */
	const missing = $derived(new Set(detail.missingDays.map((m) => `${m.facilityId}|${m.date}`)));

	let error = $state('');
	let busy = $state(false);
	let showBackups = $state(false);
	let reason = $state('');
	let gridVersion = $state(0); // bumped to redraw the grid's selects after a failed edit
	let resolving = $state(false);
	let elapsed = $state(0);
	let outcome = $state<SolveOutcome | null>(null);
	let renaming = $state(false);
	let newName = $state('');
	/** The cell whose cost lines are shown (facilityId|date): a tap target for touch screens without tooltips. */
	let openCost = $state<string | null>(null);

	const days = $derived(monthDays(ym.year, ym.month));
	const providerName = $derived(new Map(data.providers.map((p) => [p.id, p.name])));
	const holidays = $derived(new Map(data.holidays.map((h) => [h.date, h.name])));
	const closures = $derived(
		new Map(data.closures.map((c) => [`${c.facilityId}|${c.date}`, c.reason]))
	);
	const slots = $derived(new Map(detail.slots.map((s) => [`${s.facilityId}|${s.date}`, s])));

	/** Facilities open at any point this month, in name order. */
	const facilities = $derived(
		data.facilities
			.filter(
				(f) =>
					(!f.activeFrom || f.activeFrom <= days[days.length - 1]) &&
					(!f.activeTo || f.activeTo >= days[0])
			)
			.sort((a, b) => a.name.localeCompare(b.name))
	);

	/** Why a facility needs no coverage on a day, or null when it does. */
	function closedReason(facilityId: number, date: string): string | null {
		const f = data.facilities.find((x) => x.id === facilityId);
		if (f && ((f.activeFrom && date < f.activeFrom) || (f.activeTo && date > f.activeTo)))
			return 'Not open';
		const key = `${facilityId}|${date}`;
		return closures.has(key) ? (closures.get(key) ?? 'Closed') : null;
	}

	/** A cell's look: closed (no coverage needed), empty (needs a provider), missing (history gap). */
	function slotClass(facilityId: number, date: string): string {
		const key = `${facilityId}|${date}`;
		const filled = slots.has(key);
		const closed = closedReason(facilityId, date) != null;
		return [
			closed && !filled ? 'closed' : '',
			!closed && !filled ? 'empty' : '',
			missing.has(key) ? 'missing' : ''
		]
			.filter(Boolean)
			.join(' ');
	}

	const facilityById = $derived(new Map(data.facilities.map((f) => [f.id, f])));
	const noBalancing = $derived(data.providers.filter((p) => p.noBalancing));

	/**
	 * Where each provider works each day, to label the choices in a cell. On a day covering a facility together
	 * with a partner (the one it is covered with, or on weekends the one it is covered with on weekends or its
	 * fallback), the partner: the day counts through it.
	 */
	const workingAt = $derived.by(() => {
		const map = new Map<string, number>();
		for (const s of detail.slots) {
			const key = `${s.providerId}|${s.date}`;
			if (!map.has(key) || partnersOf(facilityById.get(s.facilityId), s.date).length === 0)
				map.set(key, s.facilityId);
		}
		return map;
	});

	/** For a weekend-covered facility: the partner facility whose provider also covers it that day, if any. */
	function weekendVia(f: (typeof facilities)[number], date: string, providerId: number) {
		if (f.coveredWithId != null) return undefined; // shown by the covered-with marker
		const via = viaPartner(f, date, providerId, (id) => slots.get(`${id}|${date}`)?.providerId);
		return via == null ? undefined : facilityById.get(via);
	}

	/** For a facility covered with another on a date: the provider at that other facility, if any. */
	function hostProvider(facilityId: number, date: string): number | undefined {
		const host = facilityById.get(facilityId)?.coveredWithId;
		return host == null ? undefined : slots.get(`${host}|${date}`)?.providerId;
	}

	/** Costs attached to a cell: the facility's own, plus date costs of whoever works it. */
	const cellCosts = $derived.by(() => {
		const map = new Map<string, { total: number; lines: string[] }>();
		for (const c of costs) {
			if (!c.date) continue;
			const facilityId = c.facilityId ?? workingAt.get(`${c.providerId}|${c.date}`);
			if (facilityId == null) continue;
			const key = `${facilityId}|${c.date}`;
			const entry = map.get(key) ?? { total: 0, lines: [] };
			entry.total += c.cost;
			entry.lines.push(`${c.description} (${c.cost})`);
			map.set(key, entry);
		}
		return map;
	});

	const costByRule = $derived(
		Object.entries(detail.evaluation?.costByRule ?? {})
			.filter(([, cost]) => cost !== 0)
			.sort((a, b) => b[1] - a[1])
	);

	/** Days, weekend days and holidays per provider this month. */
	const tally = $derived.by(() => {
		const rows = new Map(
			data.providers.map((p) => [
				p.id,
				{
					name: p.name,
					shortName: p.shortName,
					noBalancing: p.noBalancing ?? false,
					days: 0,
					weekend: 0,
					holidays: 0,
					cost: 0
				}
			])
		);
		// A day covering a facility and the one covered with it counts once.
		const counted = new Set<string>();
		for (const s of detail.slots) {
			const row = rows.get(s.providerId);
			if (!row || counted.has(`${s.providerId}|${s.date}`)) continue;
			counted.add(`${s.providerId}|${s.date}`);
			row.days++;
			if (isWeekend(s.date)) row.weekend++;
			if (holidays.has(s.date)) row.holidays++;
		}
		for (const c of costs) {
			const row = rows.get(c.providerId);
			if (row) row.cost += c.cost;
		}
		return [...rows.values()]
			.filter((r) => r.days > 0 || r.cost > 0)
			.sort((a, b) => a.shortName.localeCompare(b.shortName));
	});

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

	const slotPath = (facilityId: number, date: string) => ({ id: schedule.id, facilityId, date });

	function setProvider(facilityId: number, date: string, value: string) {
		run(async () => {
			detail = await call(
				api.PUT('/api/schedules/{id}/slots/{facilityId}/{date}', {
					params: { path: slotPath(facilityId, date) },
					body: { providerId: value ? Number(value) : null, reason: reason || null }
				})
			);
			if (isOfRecord) await invalidate('app:schedule'); // reload the audit trail
		});
	}

	function setBackup(facilityId: number, date: string, value: string) {
		run(async () => {
			detail = await call(
				api.PUT('/api/schedules/{id}/slots/{facilityId}/{date}/backup', {
					params: { path: slotPath(facilityId, date) },
					body: { backupProviderId: value ? Number(value) : null, reason: reason || null }
				})
			);
			if (isOfRecord) await invalidate('app:schedule');
		});
	}

	function togglePin(facilityId: number, date: string, pinned: boolean) {
		run(async () => {
			await call(
				api.PUT('/api/schedules/{id}/slots/{facilityId}/{date}/pinned', {
					params: { path: slotPath(facilityId, date) },
					body: { pinned }
				})
			);
			detail = {
				...detail,
				slots: detail.slots.map((s) =>
					s.facilityId === facilityId && s.date === date ? { ...s, pinned } : s
				)
			};
		});
	}

	async function resolve() {
		resolving = true;
		outcome = null;
		elapsed = 0;
		const timer = setInterval(() => elapsed++, 1000);
		await run(async () => {
			const result = await call(
				api.POST('/api/schedules/{id}/resolve', {
					params: { path: { id: schedule.id } },
					body: { timeLimitSeconds: 30 }
				})
			);
			if (result.scheduleId != null) await goto(`/schedules/${result.scheduleId}`);
			else outcome = result;
		});
		clearInterval(timer);
		resolving = false;
	}

	function publish() {
		if (
			!confirm(
				`Publish this schedule for ${monthName(ym)}? A published schedule can be edited (with an audit trail) but not deleted or unpublished. A snapshot of the database is saved first.`
			)
		)
			return;
		run(async () => {
			detail = await call(
				api.POST('/api/schedules/{id}/publish', { params: { path: { id: schedule.id } } })
			);
			await invalidate('app:schedule');
		});
	}

	function moveToHistory() {
		if (
			!confirm(
				`Move this schedule for ${monthName(ym)} to history? It will no longer be scored against the rules, its pins are cleared, and edits go on being recorded in the audit trail. This can't be undone.`
			)
		)
			return;
		run(async () => {
			detail = await call(
				api.POST('/api/schedules/{id}/history', {
					params: { path: { id: schedule.id } },
					body: { reason: reason || null }
				})
			);
			await invalidate('app:schedule');
		});
	}

	function copy() {
		run(async () => {
			const row = await call(
				api.POST('/api/schedules/{id}/copy', {
					params: { path: { id: schedule.id } },
					body: { name: null }
				})
			);
			await goto(`/schedules/${row.id}`);
		});
	}

	function remove() {
		if (!confirm('Delete this draft?')) return;
		run(async () => {
			await call(api.DELETE('/api/schedules/{id}', { params: { path: { id: schedule.id } } }));
			await goto(`/schedules?month=${formatYearMonth(ym)}`);
		});
	}

	function startRename() {
		newName = schedule.name ?? '';
		renaming = true;
	}

	function saveName(event: SubmitEvent) {
		event.preventDefault();
		run(async () => {
			await call(
				api.PUT('/api/schedules/{id}/name', {
					params: { path: { id: schedule.id } },
					body: { name: newName.trim() || null }
				})
			);
			detail = { ...detail, schedule: { ...schedule, name: newName.trim() || null } };
			renaming = false;
		});
	}

	const auditField = (field: string) => (field === 'backup' ? 'Backup' : 'Provider');
	/** What an audit entry did, in words. */
	function auditChange(a: (typeof data.audit)[number]): string {
		if (a.field === 'import') return 'Imported history';
		if (a.field === 'history') return 'Moved to history';
		return `${auditField(a.field)}: ${nameOf(a.oldProviderId)} → ${nameOf(a.newProviderId)}`;
	}
	const nameOf = (id: number | null | undefined) =>
		id == null ? '—' : (providerName.get(id) ?? `#${id}`);
</script>

<svelte:head>
	<title>{schedule.name ?? defaultName} · {monthName(ym)}</title>
</svelte:head>

<p class="small"><a href="/schedules?month={formatYearMonth(ym)}">‹ {monthName(ym)}</a></p>

<div class="row title">
	{#if renaming}
		<form class="row" onsubmit={saveName}>
			<label class="visually-hidden" for="name">{Noun} name</label>
			<input id="name" bind:value={newName} placeholder={defaultName} />
			<button type="submit" disabled={busy}>Save</button>
			<button type="button" onclick={() => (renaming = false)}>Cancel</button>
		</form>
	{:else}
		<h1>{schedule.name ?? defaultName}</h1>
		{#if !frozen}<button class="link small" onclick={startRename}>Rename</button>{/if}
	{/if}
	<span class="badge" class:ok={isPublished} class:accent={isHistory}>{schedule.status}</span>
</div>

<div class="row actions">
	{#if !isOfRecord && !frozen}
		<button onclick={resolve} disabled={busy}>
			{resolving ? `Re-solving… ${elapsed} s` : 'Re-solve (keeps pins)'}
		</button>
		<button onclick={copy} disabled={busy}>Copy as draft</button>
	{/if}
	{#if !isOfRecord}
		<button
			class="primary"
			onclick={publish}
			disabled={busy || frozen || !detail.evaluation?.isFeasible || detail.resolveReason != null}
			title={detail.resolveReason ?? undefined}
		>
			Publish
		</button>
		<button class="danger" onclick={remove} disabled={busy}>Delete</button>
	{/if}
	{#if canMoveToHistory}
		<button onclick={moveToHistory} disabled={busy}>Move to history</button>
	{/if}
	<a href="/schedules/print?id={schedule.id}" target="_blank" rel="noopener">Print view</a>
	<label class="row small muted">
		<input type="checkbox" bind:checked={showBackups} /> Show backups
	</label>
</div>

{#if error}<p class="error" role="alert">{error}</p>{/if}
{#if outcome}<SolveOutcomeView {outcome} />{/if}

{#if frozen}
	<p class="notice small">
		{monthName(ym)} now has a
		<a href="/schedules/{detail.supersededById}">published schedule</a>, so this draft is read-only.
		It can't be changed, re-solved, copied or published; it can only be deleted. Edit the published
		schedule instead.
	</p>
{:else if detail.resolveReason}
	<p class="error small" role="alert">{detail.resolveReason}</p>
{/if}
{#if detail.earlierDrafts.length > 0 && !frozen}
	<p class="notice small">
		Earlier {detail.earlierDrafts.length === 1 ? 'month' : 'months'} not yet published; this draft is
		balanced against {detail.earlierDrafts.length === 1 ? 'its' : 'their'} latest
		{detail.earlierDrafts.length === 1 ? 'draft' : 'drafts'}:
		{#each detail.earlierDrafts as d, i (d.id)}{i > 0 ? ', ' : ''}<a href="/schedules/{d.id}">
				{monthName({ year: d.year, month: d.month })} ({d.name ?? `#${d.id}`})
			</a>{/each}. If {detail.earlierDrafts.length === 1 ? 'it changes' : 'any of them change'}, or
		another draft is published instead, this draft must be re-solved before it can be published.
	</p>
{/if}

{#if isOfRecord}
	<p class="notice small row">
		{#if isHistory}
			This is a Calendar: a record of past coverage, not checked against the current rules. Changes
			are recorded in the audit trail.
		{:else}
			This schedule is published. Changes are recorded in the audit trail.
		{/if}
		<label class="row">
			Reason for changes <input bind:value={reason} placeholder="optional" size="30" />
		</label>
	</p>
{/if}

{#snippet slotCell(f: (typeof facilities)[number], date: string)}
	{@const closed = closedReason(f.id, date)}
	{@const slot = slots.get(`${f.id}|${date}`)}
	{@const cost = cellCosts.get(`${f.id}|${date}`)}
	{@const host = f.coveredWithId == null ? undefined : facilityById.get(f.coveredWithId)}
	{@const withHost = hostProvider(f.id, date)}
	{@const via = slot ? weekendVia(f, date, slot.providerId) : undefined}
	{#if closed && !slot}
		<span class="muted small">{closed}</span>
	{:else}
		<div class="cell">
			<select
				aria-label="{f.name}, {shortDate(date)}"
				value={slot?.providerId ?? ''}
				disabled={busy || frozen}
				onchange={(e) => setProvider(f.id, date, e.currentTarget.value)}
			>
				<option value="">— none —</option>
				{#if host}
					<!-- Covered with another facility: its provider, or a no-balancing provider alone. -->
					{#if withHost != null}
						<option value={withHost}>
							{providerName.get(withHost)} (with {host.code})
						</option>
					{/if}
					{#each noBalancing as p (p.id)}
						{#if p.id !== withHost}<option value={p.id}>{p.name} (NB)</option>{/if}
					{/each}
					{#if slot && slot.providerId !== withHost && !noBalancing.some((p) => p.id === slot.providerId)}
						<option value={slot.providerId}>
							{providerName.get(slot.providerId)}
						</option>
					{/if}
				{:else}
					{#each data.providers as p (p.id)}
						{@const elsewhere = workingAt.get(`${p.id}|${date}`)}
						<option value={p.id}>
							{p.name}{elsewhere != null && elsewhere !== f.id
								? ` (at ${data.facilities.find((x) => x.id === elsewhere)?.code})`
								: ''}
						</option>
					{/each}
				{/if}
			</select>
			{#if host && slot && slot.providerId === withHost}
				<span class="via small muted" title="Covered with {host.name}">
					via {host.code}
				</span>
			{:else if via}
				<span class="via small muted" title="Covered together with {via.name} this weekend day">
					via {via.code}
				</span>
			{/if}
			{#if slot && !isHistory && !frozen}
				<button
					class="pin"
					class:on={slot.pinned}
					aria-pressed={slot.pinned}
					title={slot.pinned
						? 'Pinned: re-solving keeps this. Click to unpin.'
						: 'Pin: keep this when re-solving'}
					disabled={busy}
					onclick={() => togglePin(f.id, date, !slot.pinned)}
				>
					{slot.pinned ? 'Pinned' : 'Pin'}
				</button>
			{/if}
			{#if cost && cost.total !== 0}
				<button
					class="cost"
					class:credit={cost.total < 0}
					title={cost.lines.join('\n')}
					aria-expanded={openCost === `${f.id}|${date}`}
					aria-label="Cost {cost.total}: show why"
					onclick={() => (openCost = openCost === `${f.id}|${date}` ? null : `${f.id}|${date}`)}
				>
					{cost.total}
				</button>
			{/if}
		</div>
		{#if cost && openCost === `${f.id}|${date}`}
			<ul class="cost-lines small">
				{#each cost.lines as line, i (i)}<li>{line}</li>{/each}
			</ul>
		{/if}
		{#if showBackups && slot}
			<select
				class="backup"
				aria-label="Backup for {f.name}, {shortDate(date)}"
				value={slot.backupProviderId ?? ''}
				disabled={busy || frozen}
				onchange={(e) => setBackup(f.id, date, e.currentTarget.value)}
			>
				<option value="">no backup</option>
				{#each data.providers as p (p.id)}
					{#if p.id !== slot.providerId}<option value={p.id}>{p.name}</option>{/if}
				{/each}
			</select>
		{/if}
	{/if}
{/snippet}

{#snippet auditTrail()}
	{#if data.audit.length > 0}
		<h2>Audit trail</h2>
		<div class="table-scroll">
			<table class="small">
				<thead>
					<tr>
						<th>When</th><th>By</th><th>Day</th><th>Facility</th><th>Change</th><th>Reason</th>
					</tr>
				</thead>
				<tbody>
					{#each data.audit as a (a.id)}
						<tr>
							<td>{new Date(a.changedAt).toLocaleString()}</td>
							<td>{a.changedBy}</td>
							<td>{a.date ? shortDate(a.date) : ''}</td>
							<td>
								{a.facilityId == null
									? ''
									: (data.facilities.find((f) => f.id === a.facilityId)?.name ??
										`#${a.facilityId}`)}
							</td>
							<td>{auditChange(a)}</td>
							<td>{a.reason ?? ''}</td>
						</tr>
					{/each}
				</tbody>
			</table>
		</div>
	{/if}
{/snippet}

<div class="layout">
	<div class="main">
		{#if phone.current}
			{#key gridVersion}
				<ol class="day-cards">
					{#each days as date (date)}
						<li class:weekend={isWeekend(date)} class:holiday={holidays.has(date)}>
							<h3>
								{dayLabel(date)}
								{#if holidays.has(date)}<span class="holiday-name">{holidays.get(date)}</span>{/if}
							</h3>
							{#each facilities as f (f.id)}
								<div class="slot {slotClass(f.id, date)}">
									<span class="code" title={f.name}>{f.code}</span>
									<div>{@render slotCell(f, date)}</div>
								</div>
							{/each}
						</li>
					{/each}
				</ol>
			{/key}
		{:else}
			<div class="grid-wrap" use:fitToWindow>
				{#key gridVersion}
					<table class="grid">
						<thead>
							<tr>
								<th>Day</th>
								{#each facilities as f (f.id)}<th>
										{f.name} <span class="code">{f.code}</span>
									</th>{/each}
							</tr>
						</thead>
						<tbody>
							{#each days as date (date)}
								<tr class:weekend={isWeekend(date)} class:holiday={holidays.has(date)}>
									<th scope="row" class="day">
										{dayLabel(date)}
										{#if holidays.has(date)}<div class="small holiday-name">
												{holidays.get(date)}
											</div>{/if}
									</th>
									{#each facilities as f (f.id)}
										<td class={slotClass(f.id, date)}>{@render slotCell(f, date)}</td>
									{/each}
								</tr>
							{/each}
						</tbody>
					</table>
				{/key}
			</div>
		{/if}
		{#if !phone.current}{@render auditTrail()}{/if}
	</div>

	<aside>
		{#if isHistory}
			<section class="card">
				<h2>Not scored</h2>
				<p class="small muted">
					History records what happened. It isn't checked against today's rules, but it still counts
					toward balancing in later months.
				</p>
				{#if detail.missingDays.length === 0}
					<p class="small">
						<span class="badge ok">Complete</span> Every facility-day that needed coverage has a provider.
					</p>
				{:else}
					<div class="error small">
						<strong>
							{detail.missingDays.length} facility-day{detail.missingDays.length === 1 ? '' : 's'} with
							no provider
						</strong>
						<p>
							Balancing counts a missing day as nobody working it. Add the provider if it is known.
						</p>
						<ul class="missing-list">
							{#each detail.missingDays as m (`${m.facilityId}|${m.date}`)}
								<li>
									{shortDate(m.date)}, {facilityById.get(m.facilityId)?.name ?? `#${m.facilityId}`}
								</li>
							{/each}
						</ul>
					</div>
				{/if}
			</section>
		{/if}
		{#if detail.evaluation}
			<section class="card">
				<h2>Score</h2>
				<p class="total">
					<span class="num">{detail.evaluation.totalCost}</span>
					<span class="muted small">lower is better</span>
				</p>
				{#if !detail.evaluation.isFeasible}
					<div class="error">
						<strong>Breaks hard rules:</strong>
						<ul>
							{#each detail.evaluation.violations as v, i (i)}<li>{v.description}</li>{/each}
						</ul>
					</div>
				{/if}
				{#if costByRule.length > 0}
					<table class="small full">
						<tbody>
							{#each costByRule as [rule, cost] (rule)}
								<tr><td>{ruleLabel(rule)}</td><td class="num">{cost}</td></tr>
							{/each}
						</tbody>
					</table>
				{/if}
				{#if detail.evaluation.backupWarnings.length > 0}
					<div class="notice small warnings">
						<strong>Backups</strong>
						<ul>
							{#each detail.evaluation.backupWarnings as w, i (i)}<li>{w}</li>{/each}
						</ul>
					</div>
				{/if}
			</section>
		{/if}

		<section class="card">
			<h2>Per provider</h2>
			<table class="small full">
				<thead>
					<tr>
						<th>Provider</th><th class="num">Days</th><th class="num">Wknd</th><th class="num">
							Hol
						</th>{#if !isHistory}<th class="num">Cost</th>{/if}
					</tr>
				</thead>
				<tbody>
					{#each tally as row (row.name)}
						<tr>
							<td>
								{row.name}{#if row.noBalancing}{' '}
									<span class="muted" title="No balancing: left out of fair shares">(NB)</span>{/if}
							</td>
							<td class="num">{row.days}</td>
							<td class="num">{row.weekend}</td>
							<td class="num">{row.holidays}</td>
							{#if !isHistory}<td class="num">{row.cost}</td>{/if}
						</tr>
					{/each}
				</tbody>
			</table>
			<p class="muted small">
				Weekend days are Friday to Sunday. (NB) marks a no-balancing provider: placed first on the
				slots they prefer, and left out of fair shares.
			</p>
		</section>

		{#if costs.length > 0}
			<section class="card">
				<details>
					<summary>All costs ({costs.length})</summary>
					<ul class="small costs">
						{#each [...costs].sort((a, b) => b.cost - a.cost) as c, i (i)}
							<li><span class="num">{c.cost}</span> {c.description}</li>
						{/each}
					</ul>
				</details>
			</section>
		{/if}
	</aside>
</div>

{#if phone.current}
	{@render auditTrail()}
{/if}

<style>
	.title h1 {
		margin: 0;
	}

	.actions {
		margin: 0.75rem 0 1rem;
	}

	.main {
		min-width: 0;
	}

	.layout {
		display: grid;
		grid-template-columns: minmax(0, 1fr) 320px;
		gap: 1.25rem;
		align-items: start;
		margin-top: 1rem;
	}

	@media (max-width: 1000px) {
		.layout {
			grid-template-columns: 1fr;
		}
	}

	/* Scrolls both ways inside a height set by fitToWindow, so the sideways scroll bar stays on screen. */
	.grid-wrap {
		overflow: auto;
	}

	/* The facility names stay in view while the grid scrolls down. */
	.grid thead th {
		position: sticky;
		top: 0;
		z-index: 2;
		/* Borders collapse half outside a cell, so the sticky header draws its own bottom edge. */
		box-shadow: 0 1px 0 var(--border);
	}

	.grid thead th:first-child {
		z-index: 3;
	}

	.grid th,
	.grid td {
		padding: 0.25rem 0.4rem;
	}

	/* The day column stays in view when a narrow window (a tablet) scrolls the grid sideways. */
	.grid .day,
	.grid thead th:first-child {
		position: sticky;
		left: 0;
	}

	.grid .day {
		z-index: 1;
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

	.holiday-name {
		color: var(--warn);
		font-weight: 400;
	}

	.grid td.empty {
		background: var(--danger-soft) !important;
	}

	/* History: a day that needed coverage and has no provider. */
	.grid td.missing {
		box-shadow: inset 0 0 0 2px var(--danger);
	}

	.missing-list {
		max-height: 12rem;
		overflow-y: auto;
		margin: 0.25rem 0 0;
		padding-left: 1.1rem;
	}

	.grid td.closed {
		background: repeating-linear-gradient(
			-45deg,
			#f2f3f5,
			#f2f3f5 6px,
			#e9ebee 6px,
			#e9ebee 12px
		) !important;
	}

	.cell {
		display: flex;
		gap: 0.3rem;
		align-items: center;
	}

	.via {
		white-space: nowrap;
	}

	.cell select {
		min-width: 9rem;
		padding: 0.15rem 0.3rem;
	}

	select.backup {
		margin-top: 0.2rem;
		font-size: 0.8rem;
		padding: 0.1rem 0.3rem;
		color: var(--muted);
		width: 100%;
	}

	.pin {
		font-size: 0.75rem;
		padding: 0.1rem 0.4rem;
		color: var(--muted);
	}

	.pin.on {
		background: var(--accent-soft);
		border-color: var(--accent);
		color: var(--accent);
		font-weight: 600;
	}

	.cost {
		font-size: 0.75rem;
		font-weight: 600;
		color: var(--warn);
		background: var(--warn-soft);
		border-radius: 999px;
		padding: 0 0.4rem;
		cursor: help;
	}

	/* The cost badge is a button: tapping it lists the costs (a tooltip can't be read on touch). */
	button.cost {
		border: none;
		min-height: 0;
		line-height: 1.45;
		cursor: pointer;
	}

	.cost-lines {
		margin: 0.25rem 0 0;
		padding-left: 1.1rem;
		color: var(--muted);
	}

	/* The phone layout: a card per day, a row per facility. */
	.day-cards {
		list-style: none;
		margin: 0;
		padding: 0;
		display: flex;
		flex-direction: column;
		gap: 0.5rem;
	}

	.day-cards > li {
		background: var(--surface);
		border: 1px solid var(--border);
		border-radius: var(--radius);
		padding: 0.4rem 0.5rem;
	}

	.day-cards > li.weekend {
		background: var(--weekend);
	}

	.day-cards > li.holiday {
		background: var(--holiday);
	}

	.day-cards h3 {
		font-size: 1rem;
		margin: 0 0 0.25rem;
		display: flex;
		gap: 0.5rem;
		align-items: baseline;
	}

	.day-cards .slot {
		display: grid;
		grid-template-columns: 3.25rem minmax(0, 1fr);
		align-items: center;
		gap: 0.4rem;
		padding: 0.2rem 0.25rem;
		border-radius: var(--radius);
	}

	.day-cards .slot + .slot {
		margin-top: 0.15rem;
	}

	.day-cards .slot.empty {
		background: var(--danger-soft);
	}

	.day-cards .slot.missing {
		box-shadow: inset 0 0 0 2px var(--danger);
	}

	.day-cards .slot.closed {
		background: repeating-linear-gradient(-45deg, #f2f3f5, #f2f3f5 6px, #e9ebee 6px, #e9ebee 12px);
	}

	.day-cards .cell select {
		flex: 1;
		min-width: 0;
	}

	/* A preferred facility earns a credit: shown in green, below 0. */
	.cost.credit {
		color: var(--ok);
		background: var(--ok-soft);
	}

	aside {
		display: flex;
		flex-direction: column;
		gap: 1rem;
	}

	aside h2 {
		margin-top: 0;
	}

	.total {
		display: flex;
		align-items: baseline;
		gap: 0.5rem;
		margin: 0 0 0.75rem;
	}

	.total .num {
		font-size: 2rem;
		font-weight: 700;
		font-variant-numeric: tabular-nums;
	}

	table.full {
		width: 100%;
	}

	.warnings {
		margin-top: 0.75rem;
	}

	ul {
		margin: 0.25rem 0 0;
		padding-left: 1.1rem;
	}

	ul.costs {
		max-height: 24rem;
		overflow-y: auto;
	}

	ul.costs .num {
		display: inline-block;
		min-width: 2.5rem;
		font-weight: 600;
	}
</style>
