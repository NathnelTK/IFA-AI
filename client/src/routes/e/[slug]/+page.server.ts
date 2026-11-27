import { env } from '$env/dynamic/private';
import { error, redirect } from '@sveltejs/kit';
import type { PageServerLoad } from './$types';

export const load: PageServerLoad = async ({ params, fetch }) => {
	const apiBase = (env.API_INTERNAL_URL || 'http://localhost:5011').replace(/\/+$/, '');
	const response = await fetch(`${apiBase}/api/public-sites/educators/${encodeURIComponent(params.slug)}`, { redirect: 'manual' });
	if (response.status === 301 || response.status === 308) {
		const location = response.headers.get('location');
		if (location && /^\/e\/[a-z0-9-]{3,100}$/.test(location)) redirect(308, location);
	}
	if (response.status === 404) error(404, 'Educator profile not found');
	if (!response.ok) error(502, 'Educator profile temporarily unavailable');
	return { profile: await response.json() };
};
