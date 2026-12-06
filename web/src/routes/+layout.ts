import { redirect } from '@sveltejs/kit';
import { api } from '#lib/api/client.ts';
import type { LayoutLoad } from './$types';

// A single-page app: everything renders in the browser and talks to the API with the session cookie.
export const ssr = false;
export const prerender = false;

export const load: LayoutLoad = async ({ url, depends }) => {
	depends('app:session');
	const { data, response } = await api.GET('/api/auth/me');
	const user = response.ok && data ? data : null;
	const onLogin = url.pathname === '/login';
	if (!user && !onLogin)
		redirect(307, `/login?next=${encodeURIComponent(url.pathname + url.search)}`);
	if (user && onLogin) redirect(307, '/');
	// Providers have no permissions yet: only their own account.
	if (user && user.role !== 'Admin' && url.pathname !== '/account') redirect(307, '/account');
	return { user, isAdmin: user?.role === 'Admin' };
};
