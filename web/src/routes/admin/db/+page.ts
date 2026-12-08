import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:db');
	const [info, snapshots] = await Promise.all([
		call(api.GET('/api/db')),
		call(api.GET('/api/db/snapshots'))
	]);
	return { info, snapshots };
};
