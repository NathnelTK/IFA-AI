import { env } from '$env/dynamic/private';
import { error, redirect } from '@sveltejs/kit';
import type { PageServerLoad } from './$types';

export const load: PageServerLoad = async ({ params, fetch, url }) => {
	const apiBase = (env.API_INTERNAL_URL || 'http://localhost:5011').replace(/\/+$/, '');
	const suffix = params.page ? `/${encodeURIComponent(params.page)}` : '';
	const response = await fetch(`${apiBase}/api/public-sites/organizations/${encodeURIComponent(params.slug)}${suffix}`, { redirect: 'manual' });
	if (response.status === 301 || response.status === 308) throw redirect(308, response.headers.get('location') ?? '/');
	if (!response.ok) throw error(404, 'Organization site not found');
	// Only app hosts can submit the ordinary login form to the BFF; public hosts use central sign-in.
	const localSignIn = ['localhost', '127.0.0.1', env.APP_HOST || 'app.witforge.com'].includes(url.hostname) || url.hostname.endsWith('.vercel.app');
	return { site: await response.json(), basePath: `/org/${params.slug}`, localSignIn };
};
