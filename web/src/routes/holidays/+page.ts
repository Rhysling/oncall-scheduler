import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ url, depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:holidays');
	const requested = Number(url.searchParams.get('year'));
	const year =
		Number.isInteger(requested) && requested >= 2000 && requested <= 2100
			? requested
			: new Date().getFullYear() + (new Date().getMonth() === 11 ? 1 : 0);
	const holidays = await call(
		api.GET('/api/holidays', { params: { query: { from: `${year}-01-01`, to: `${year}-12-31` } } })
	);
	return { year, holidays: holidays.sort((a, b) => a.date.localeCompare(b.date)) };
};
