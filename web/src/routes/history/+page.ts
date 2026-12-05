import { api, call } from '#lib/api/client.ts';
import { addMonths, monthRange, type YearMonth } from '#lib/dates.ts';
import { monthsBetween } from '#lib/history.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:history');

	const { date: historyStart } = await call(api.GET('/api/settings/history-start'));

	// From the history start, or 12 months back (the holiday window) if that is earlier, through this month.
	const now = new Date();
	const thisMonth: YearMonth = { year: now.getFullYear(), month: now.getMonth() + 1 };
	const yearBack = addMonths(thisMonth, -12);
	const start: YearMonth =
		historyStart && historyStart < monthRange(yearBack.year, yearBack.month).from
			? { year: Number(historyStart.slice(0, 4)), month: Number(historyStart.slice(5, 7)) }
			: yearBack;
	const range = {
		from: monthRange(start.year, start.month).from,
		to: monthRange(thisMonth.year, thisMonth.month).to
	};

	const [providers, facilities, closures, holidays, coverage] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/facilities')),
		call(api.GET('/api/facilities/closures', { params: { query: range } })),
		call(api.GET('/api/holidays', { params: { query: range } })),
		call(api.GET('/api/coverage', { params: { query: range } }))
	]);
	const periods = await Promise.all(
		providers.map((p) =>
			call(api.GET('/api/providers/{id}/fte-periods', { params: { path: { id: p.id } } }))
		)
	);

	return {
		historyStart,
		range,
		months: monthsBetween(start, thisMonth),
		providers,
		facilities,
		closures,
		holidays,
		coverage,
		fte: new Map(providers.map((p, i) => [p.id, periods[i]]))
	};
};
