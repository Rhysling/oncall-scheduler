import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:providers');
	const providers = (await call(api.GET('/api/providers'))).sort((a, b) =>
		a.name.localeCompare(b.name)
	);
	const periods = await Promise.all(
		providers.map((p) =>
			call(api.GET('/api/providers/{id}/fte-periods', { params: { path: { id: p.id } } }))
		)
	);
	return { providers, fte: new Map(providers.map((p, i) => [p.id, periods[i]])) };
};
