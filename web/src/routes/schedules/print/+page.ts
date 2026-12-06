import { error } from '@sveltejs/kit';
import { api, call, type ScheduleRow } from '#lib/api/client.ts';
import { monthRange, parseYearMonth, type YearMonth } from '#lib/dates.ts';
import { monthsBetween } from '#lib/history.ts';
import type { PageLoad } from './$types';

/**
 * Printable schedules. `?id=12` prints one schedule (any status); `?from=2026-01&to=2026-06` prints the schedule of
 * record (Published or History) of each month in the range, and lists the months without one.
 */
export const load: PageLoad = async ({ url, parent }) => {
	await parent(); // the layout checks the session first
	const id = url.searchParams.get('id');
	let rows: ScheduleRow[];
	let skipped: YearMonth[] = [];
	if (id !== null) {
		if (!/^\d+$/.test(id)) error(404, 'No such schedule.');
		const { data, response } = await api.GET('/api/schedules/{id}', {
			params: { path: { id: Number(id) } }
		});
		if (response.status === 404 || !data) error(404, 'No such schedule.');
		rows = [data.schedule];
	} else {
		const from = parseYearMonth(url.searchParams.get('from'));
		const to = parseYearMonth(url.searchParams.get('to')) ?? from;
		if (!from || !to)
			error(400, 'Give a schedule id, or a month range as from=yyyy-MM&to=yyyy-MM.');
		const months = monthsBetween(from, to);
		if (months.length === 0) error(400, 'The range ends before it starts.');
		if (months.length > 36) error(400, 'Print at most 36 months at a time.');
		const all = await call(api.GET('/api/schedules'));
		const ofRecord = (m: YearMonth) =>
			all.find((s) => s.year === m.year && s.month === m.month && s.status !== 'Draft');
		rows = months.map(ofRecord).filter((s) => s !== undefined);
		skipped = months.filter((m) => !ofRecord(m));
	}

	const first = rows[0];
	const last = rows[rows.length - 1];
	const query = first
		? { from: monthRange(first.year, first.month).from, to: monthRange(last.year, last.month).to }
		: null;
	const [providers, facilities, holidays, closures, schedules] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/facilities')),
		query ? call(api.GET('/api/holidays', { params: { query } })) : [],
		query ? call(api.GET('/api/facilities/closures', { params: { query } })) : [],
		Promise.all(
			rows.map(async (row) => {
				const path = { id: row.id };
				const [detail, audit] = await Promise.all([
					call(api.GET('/api/schedules/{id}', { params: { path } })),
					row.status === 'Draft'
						? []
						: call(api.GET('/api/schedules/{id}/audit', { params: { path } }))
				]);
				return { schedule: detail.schedule, slots: detail.slots, audit };
			})
		)
	]);
	return { schedules, skipped, providers, facilities, holidays, closures, printedAt: new Date() };
};
