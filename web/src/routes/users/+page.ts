import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:users');
	const users = (await call(api.GET('/api/users'))).sort((a, b) => a.name.localeCompare(b.name));
	return { users };
};
