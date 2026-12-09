import { error } from '@sveltejs/kit';
import { api, call } from '#lib/api/client.ts';
import { monthRange } from '#lib/dates.ts';
import type { PageLoad } from './$types';

/** A schedule as a read-only list: a card per day, a line per facility. */
export const load: PageLoad = async ({ params, parent }) => {
	await parent(); // the layout checks the session first
	const id = Number(params.id);
	if (!Number.isInteger(id)) error(404, 'No such schedule.');

	const { data: detail, response } = await api.GET('/api/schedules/{id}', {
		params: { path: { id } }
	});
	if (response.status === 404 || !detail) error(404, 'No such schedule.');

	const query = monthRange(detail.schedule.year, detail.schedule.month);
	const [providers, facilities, holidays, closures] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/facilities')),
		call(api.GET('/api/holidays', { params: { query } })),
		call(api.GET('/api/facilities/closures', { params: { query } }))
	]);
	return { detail, providers, facilities, holidays, closures };
};
