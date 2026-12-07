import { api, call } from '#lib/api/client.ts';
import { monthRange, nextMonth, parseYearMonth } from '#lib/dates.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ url, depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:date-preferences');
	const ym = parseYearMonth(url.searchParams.get('month')) ?? nextMonth();
	const query = monthRange(ym.year, ym.month);
	const [providers, preferences, rules, holidays] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/preferences/dates', { params: { query } })),
		call(api.GET('/api/rules')),
		call(api.GET('/api/holidays', { params: { query } }))
	]);
	providers.sort((a, b) => a.shortName.localeCompare(b.shortName));
	const periods = await Promise.all(
		providers.map((p) =>
			call(api.GET('/api/providers/{id}/fte-periods', { params: { path: { id: p.id } } }))
		)
	);
	return {
		ym,
		providers,
		preferences,
		rules: rules.filter((r) => r.type === 'DayOfWeek'),
		holidays,
		fte: new Map(providers.map((p, i) => [p.id, periods[i]]))
	};
};
