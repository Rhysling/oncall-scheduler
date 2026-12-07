import { error } from '@sveltejs/kit';
import { api, call } from '#lib/api/client.ts';
import { monthRange } from '#lib/dates.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ params, depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:schedule');
	const id = Number(params.id);
	if (!Number.isInteger(id)) error(404, 'No such schedule.');
	const path = { id };

	const { data: detail, response } = await api.GET('/api/schedules/{id}', { params: { path } });
	if (response.status === 404 || !detail) error(404, 'No such schedule.');

	const query = monthRange(detail.schedule.year, detail.schedule.month);
	const [providers, facilities, holidays, closures, audit] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/facilities')),
		call(api.GET('/api/holidays', { params: { query } })),
		call(api.GET('/api/facilities/closures', { params: { query } })),
		call(api.GET('/api/schedules/{id}/audit', { params: { path } }))
	]);
	providers.sort((a, b) => a.shortName.localeCompare(b.shortName));
	return { detail, providers, facilities, holidays, closures, audit };
};
