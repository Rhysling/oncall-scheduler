import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:rules');
	const [providers, rules] = await Promise.all([
		call(api.GET('/api/providers')),
		call(api.GET('/api/rules'))
	]);
	return { providers: providers.sort((a, b) => a.shortName.localeCompare(b.shortName)), rules };
};
