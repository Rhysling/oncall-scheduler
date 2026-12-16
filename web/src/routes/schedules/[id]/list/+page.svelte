<script lang="ts">
	import { dayLabel, formatYearMonth, isWeekend, monthDays, monthName } from '#lib/dates.ts';
	import { viaPartner } from '#lib/partners.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const schedule = $derived(data.detail.schedule);
	/** A history month is shown as a "Calendar"; a draft or published month as a "schedule". */
	const noun = $derived(schedule.status === 'History' ? 'Calendar' : 'schedule');
	const defaultName = $derived(
		`${schedule.status === 'History' ? 'Calendar' : 'Schedule'} #${schedule.id}`
	);
	const ym = $derived({ year: schedule.year, month: schedule.month });
	const days = $derived(monthDays(ym.year, ym.month));
	const providerName = $derived(new Map(data.providers.map((p) => [p.id, p.name])));
	const holidays = $derived(new Map(data.holidays.map((h) => [h.date, h.name])));
	const closures = $derived(
		new Map(data.closures.map((c) => [`${c.facilityId}|${c.date}`, c.reason]))
	);
	const slots = $derived(new Map(data.detail.slots.map((s) => [`${s.facilityId}|${s.date}`, s])));
	const facilityById = $derived(new Map(data.facilities.map((f) => [f.id, f])));

	/** Facilities open at any point this month, in name order (as on the schedule page). */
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
		const f = facilityById.get(facilityId);
		if (f && ((f.activeFrom && date < f.activeFrom) || (f.activeTo && date > f.activeTo)))
			return 'Not open';
		const key = `${facilityId}|${date}`;
		return closures.has(key) ? (closures.get(key) ?? 'Closed') : null;
	}

	/**
	 * The facility a covered-with facility (or, on a weekend, a weekend-covered one) shares its provider with, when
	 * that provider is the one working.
	 */
	function viaHost(facilityId: number, date: string, providerId: number) {
		const via = viaPartner(
			facilityById.get(facilityId),
			date,
			providerId,
			(id) => slots.get(`${id}|${date}`)?.providerId
		);
		return via == null ? undefined : facilityById.get(via);
	}
</script>

<svelte:head>
	<title>{schedule.name ?? defaultName} · {monthName(ym)} · List</title>
</svelte:head>

<p class="small"><a href="/schedules?month={formatYearMonth(ym)}">‹ {monthName(ym)}</a></p>

<div class="row title">
	<h1>{monthName(ym)}</h1>
	<span
		class="badge"
		class:ok={schedule.status === 'Published'}
		class:accent={schedule.status === 'History'}
	>
		{schedule.status}
	</span>
</div>
<p class="muted small">
	{schedule.name ?? defaultName} · view only ·
	<a href="/schedules/{schedule.id}">open the {noun}</a> to make changes
</p>

<ol class="day-cards">
	{#each days as date (date)}
		<li class:weekend={isWeekend(date)} class:holiday={holidays.has(date)}>
			<h2>
				{dayLabel(date)}
				{#if holidays.has(date)}<span class="holiday-name">{holidays.get(date)}</span>{/if}
			</h2>
			{#each facilities as f (f.id)}
				{@const slot = slots.get(`${f.id}|${date}`)}
				{@const closed = closedReason(f.id, date)}
				{@const host = slot ? viaHost(f.id, date, slot.providerId) : undefined}
				<div class="slot" class:closed={closed && !slot} class:empty={!closed && !slot}>
					<span class="code" title={f.name}>{f.code}</span>
					<span>
						{#if slot}
							{providerName.get(slot.providerId) ?? `#${slot.providerId}`}
							{#if host}<span class="small muted" title="Covered together with {host.name}">
									via {host.code}
								</span>{/if}
							{#if slot.backupProviderId != null}
								<span class="small muted">
									· backup {providerName.get(slot.backupProviderId) ?? `#${slot.backupProviderId}`}
								</span>
							{/if}
						{:else if closed}
							<span class="muted small">{closed}</span>
						{:else}
							<span class="none">— none —</span>
						{/if}
					</span>
				</div>
			{/each}
		</li>
	{/each}
</ol>

<style>
	.title {
		align-items: baseline;
	}

	.title h1 {
		margin: 0;
	}

	/* The schedule page's phone layout, as text: a card per day, a row per facility. */
	.day-cards {
		list-style: none;
		margin: 1rem 0 0;
		padding: 0;
		max-width: 32rem;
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

	h2 {
		font-size: 1rem;
		margin: 0 0 0.25rem;
		display: flex;
		gap: 0.5rem;
		align-items: baseline;
	}

	.holiday-name {
		color: var(--warn);
		font-weight: 400;
	}

	.slot {
		display: grid;
		grid-template-columns: 3.25rem minmax(0, 1fr);
		align-items: baseline;
		gap: 0.4rem;
		padding: 0.2rem 0.25rem;
		border-radius: var(--radius);
	}

	.slot + .slot {
		margin-top: 0.15rem;
	}

	.slot.empty {
		background: var(--danger-soft);
	}

	.slot.empty .none {
		color: var(--danger);
		font-weight: 600;
	}

	.slot.closed {
		background: repeating-linear-gradient(-45deg, #f2f3f5, #f2f3f5 6px, #e9ebee 6px, #e9ebee 12px);
	}
</style>
