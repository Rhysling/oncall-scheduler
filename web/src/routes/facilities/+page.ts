import { api, call } from '#lib/api/client.ts';
import { addMonths, monthRange } from '#lib/dates.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:facilities');
	// Closures from the start of this month, a year ahead.
	const now = new Date();
	const start = { year: now.getFullYear(), month: now.getMonth() + 1 };
	const end = addMonths(start, 12);
	const query = {
		from: monthRange(start.year, start.month).from,
		to: monthRange(end.year, end.month).to
	};
	const [facilities, closures] = await Promise.all([
		call(api.GET('/api/facilities')),
		call(api.GET('/api/facilities/closures', { params: { query } }))
	]);
	return {
		facilities: facilities.sort((a, b) => a.name.localeCompare(b.name)),
		closures: closures.sort((a, b) => a.date.localeCompare(b.date)),
		range: query
	};
};
