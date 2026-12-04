import { api, call } from '#lib/api/client.ts';
import { nextMonth, parseYearMonth } from '#lib/dates.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ url, depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:schedules');
	const ym = parseYearMonth(url.searchParams.get('month')) ?? nextMonth();
	const query = { year: ym.year, month: ym.month };
	const [schedules, runs] = await Promise.all([
		call(api.GET('/api/schedules', { params: { query } })),
		call(api.GET('/api/solver-runs', { params: { query } }))
	]);
	return { ym, schedules, runs };
};
