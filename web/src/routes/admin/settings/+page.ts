import { api, call } from '#lib/api/client.ts';
import type { PageLoad } from './$types';

export const load: PageLoad = async ({ depends, parent }) => {
	await parent(); // the layout checks the session first
	depends('app:settings');
	const [weights, defaults, historyStart] = await Promise.all([
		call(api.GET('/api/settings/weights')),
		call(api.GET('/api/settings/weights/defaults')),
		call(api.GET('/api/settings/history-start'))
	]);
	return { weights, defaults, historyStart: historyStart.date };
};
