import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:facility-preferences');
	const [providers, facilities, preferences] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/facilities')),
		call(api.GET('/api/preferences/facilities', { params: { query: {} } }))
	]);
	return {
		providers: providers.sort((a, b) => a.shortName.localeCompare(b.shortName)),
		facilities: facilities.sort((a, b) => a.name.localeCompare(b.name)),
		preferences
	};
};
