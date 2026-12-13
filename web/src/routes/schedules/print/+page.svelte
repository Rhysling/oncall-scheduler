<script lang="ts">
	import { monthDays, monthName, shortDate } from '#lib/dates.ts';
	import { calendarWeeks, dayLines, revision } from '#lib/printSchedule.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	const WEEKDAYS = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

	const holidays = $derived(new Map(data.holidays.map((h) => [h.date, h.name])));
	const printed = $derived(
		`${shortDate(isoDate(data.printedAt))} ${data.printedAt.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`
	);

	const pages = $derived(
		data.schedules.map(({ schedule, slots, audit }) => {
			const ym = { year: schedule.year, month: schedule.month };
			const lines = dayLines(
				monthDays(ym.year, ym.month),
				slots,
				data.facilities,
				data.providers,
				data.closures
			);
			const most = Math.max(0, ...[...lines.values()].map((l) => l.length));
			return {
				schedule,
				title: monthName(ym),
				weeks: calendarWeeks(ym.year, ym.month),
				lines,
				revision: revision(audit),
				dense: most > 5
			};
		})
	);

	const title = $derived(
		pages.length === 1
			? pages[0].title
			: pages.length > 1
				? `${pages[0].title} – ${pages[pages.length - 1].title}`
				: 'No schedules'
	);

	function isoDate(d: Date): string {
		const pad = (n: number) => String(n).padStart(2, '0');
		return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
	}

	/** An API timestamp (UTC) as a local date. */
	function day(iso: string): string {
		return shortDate(isoDate(new Date(iso)));
	}
</script>

<svelte:head>
	<title>{title} · Printable schedule</title>
</svelte:head>

<div class="toolbar">
	<button class="primary" onclick={() => window.print()} disabled={pages.length === 0}>
		Print
	</button>
	<span class="muted small">
		Letter, landscape: one page per month. Choose “Save as PDF” in the print dialog for a PDF.
	</span>
	{#if data.skipped.length > 0}
		<p class="muted small">
			No published schedule or Calendar, so not printed: {data.skipped.map(monthName).join(', ')}.
		</p>
	{/if}
</div>

{#if pages.length === 0}
	<p class="muted">Nothing to print: none of these months has a published schedule or Calendar.</p>
{/if}

{#each pages as p (p.schedule.id)}
	<article class="sheet" class:dense={p.dense}>
		<h1>{p.title}</h1>
		<div class="calendar" style:grid-template-rows="auto repeat({p.weeks.length}, 1fr)">
			{#each WEEKDAYS as name (name)}<div class="weekday">{name}</div>{/each}
			{#each p.weeks as week, w (w)}
				{#each week as date, d (d)}
					{#if date}
						<div class="day" class:holiday={holidays.has(date)}>
							<div class="date">
								<span class="number">{Number(date.slice(8))}</span>
								{#if holidays.has(date)}<span class="holiday-name">{holidays.get(date)}</span>{/if}
							</div>
							{#each p.lines.get(date) ?? [] as line (line.facility)}
								<div class="line" class:missing={line.provider === null}>
									{line.facility}-{line.provider ?? '—'}
								</div>
							{/each}
						</div>
					{:else}
						<div class="day empty"></div>
					{/if}
				{/each}
			{/each}
		</div>
		<footer>
			<span>Printed {printed}</span>
			<span class="status">{p.schedule.status}</span>
			{#if p.revision}
				<span>
					Revision {p.revision.number} — last changed {day(p.revision.lastChangedAt)} by {p.revision
						.lastChangedBy}
				</span>
			{:else if p.schedule.status !== 'Draft'}
				<span>Original (no changes)</span>
			{/if}
			<span class="id">{p.schedule.name ?? 'Schedule'} #{p.schedule.id}</span>
		</footer>
	</article>
{/each}

<style>
	@page {
		size: letter landscape;
		margin: 0.4in;
	}

	.toolbar {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 0.25rem 1rem;
		margin-bottom: 1rem;
	}

	.toolbar p {
		flex-basis: 100%;
		margin: 0;
	}

	/* The printable area of a letter page in landscape with 0.4in margins. */
	.sheet {
		width: 10.2in;
		height: 7.7in;
		display: flex;
		flex-direction: column;
		background: #fff;
		color: #000;
		/* On screen, a white border the size of the page margins makes it look like the printed page. */
		margin: 0.4in 0.4in 1.2in;
		box-shadow:
			0 0 0 0.4in #fff,
			0 0 0.4in 0.4in rgb(0 0 0 / 0.12);
		font-size: 9.5pt;
		line-height: 1.25;
		break-after: page;
	}

	.sheet:last-of-type {
		break-after: auto;
	}

	.sheet.dense {
		font-size: 8pt;
		line-height: 1.15;
	}

	h1 {
		text-align: center;
		font-size: 16pt;
		margin: 0 0 0.08in;
	}

	.calendar {
		flex: 1;
		min-height: 0;
		display: grid;
		grid-template-columns: repeat(7, 1fr);
		border-top: 1px solid #000;
		border-left: 1px solid #000;
	}

	.weekday,
	.day {
		border-right: 1px solid #000;
		border-bottom: 1px solid #000;
		padding: 0.03in 0.05in;
		overflow: hidden;
		min-width: 0;
	}

	.weekday {
		text-align: center;
		font-weight: 600;
	}

	.day.empty {
		background: #f2f2f2;
	}

	.date {
		display: flex;
		align-items: baseline;
		gap: 0.3em;
		margin-bottom: 0.03in;
	}

	.number {
		font-weight: 700;
	}

	.holiday-name {
		font-style: italic;
		font-size: 0.85em;
		white-space: nowrap;
		overflow: hidden;
		text-overflow: ellipsis;
	}

	.line {
		white-space: nowrap;
		overflow: hidden;
		text-overflow: ellipsis;
	}

	.line.missing {
		font-weight: 700;
	}

	footer {
		display: flex;
		gap: 1.5em;
		margin-top: 0.06in;
		font-size: 8pt;
	}

	footer .status {
		font-weight: 700;
		text-transform: uppercase;
	}

	footer .id {
		margin-left: auto;
	}

	@media print {
		:global(body) {
			background: #fff;
		}

		:global(main) {
			padding: 0 !important;
		}

		.toolbar {
			display: none;
		}

		.sheet {
			margin: 0;
			box-shadow: none;
		}
	}
</style>
