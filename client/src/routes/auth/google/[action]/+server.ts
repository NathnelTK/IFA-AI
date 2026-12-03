import { env } from '$env/dynamic/private';
import { error, json, type RequestEvent, type RequestHandler } from '@sveltejs/kit';
import { localReturnPath } from '$lib/auth/returnPath';
import { isLocalhost, setSessionCookies, signBffRequest } from '$lib/server/bff';

const noStore = { 'cache-control': 'no-store', 'referrer-policy': 'no-referrer' };
const move = (location: string) => new Response(null, { status: 303, headers: { ...noStore, location } });
const transient = (secure: boolean) => ({ path: '/', httpOnly: true, secure, sameSite: 'lax', maxAge: 600 }) as const;
const cookie = (event: RequestEvent, name: 'flow' | 'mfa') => `${isLocalhost(event.url.hostname) ? '' : '__Host-'}witforge-google-${name}`;

async function upstream(event: RequestEvent, path: 'internal/google/start' | 'internal/google/finish' | 'auth/login/mfa', body: object) {
	const target = new URL(`${(env.API_INTERNAL_URL || 'http://localhost:5011').replace(/\/+$/, '')}/api/${path}`);
	const headers = new Headers({ 'content-type': 'application/json' });
	signBffRequest(event, headers, target, 'POST', 'App');
	if (!headers.has('x-witforge-signature')) return null;
	try {
		const response = await fetch(target, { method: 'POST', headers, body: JSON.stringify(body), redirect: 'error', signal: AbortSignal.timeout(20000) });
		return { ok: response.ok, status: response.status, data: await response.json() as Record<string, unknown> };
	} catch { return null; }
}

function consumeSession(event: RequestEvent, data: Record<string, unknown>) {
	if (typeof data.sessionToken !== 'string' || typeof data.csrfToken !== 'string') return false;
	setSessionCookies(event, data.sessionToken, data.csrfToken, isLocalhost(event.url.hostname));
	return true;
}

export const POST: RequestHandler = async (event) => {
	if (event.request.headers.get('origin') !== event.url.origin) throw error(403, 'A same-origin sign-in request is required.');
	if (event.params.action === 'start') {
		const data = await event.request.formData();
		const intent = data.get('intent');
		if (intent !== 'SignIn' && intent !== 'Educator' && intent !== 'Learner') throw error(400, 'Invalid sign-in request.');
		const result = await upstream(event, 'internal/google/start', { intent });
		if (!result?.ok || result.data.redirectUri !== event.url.origin + '/auth/google/callback' || typeof result.data.ticket !== 'string'
			|| typeof result.data.authorizeUrl !== 'string' || new URL(result.data.authorizeUrl).origin !== 'https://accounts.google.com') return json({ message: 'Google sign-in is unavailable on this site.' }, { status: 503, headers: noStore });
		event.cookies.set(cookie(event, 'flow'), JSON.stringify({ ticket: result.data.ticket, returnTo: localReturnPath(data.get('returnTo')) }), transient(!isLocalhost(event.url.hostname)));
		return json({ authorizeUrl: result.data.authorizeUrl }, { headers: noStore });
	}
	if (event.params.action !== 'mfa') throw error(404);
	const challengeToken = event.cookies.get(cookie(event, 'mfa'));
	const { code } = await event.request.json();
	if (!challengeToken || typeof code !== 'string' || !code.length || code.length > 32) throw error(400, 'Restart Google sign-in.');
	const result = await upstream(event, 'auth/login/mfa', { challengeToken, code });
	if (!result?.ok || !consumeSession(event, result.data)) return json({ message: 'The code is invalid or expired. Restart sign-in if needed.' }, { status: result?.status === 429 ? 429 : 401, headers: noStore });
	event.cookies.delete(cookie(event, 'mfa'), { path: '/' });
	return json({}, { headers: noStore });
};

export const GET: RequestHandler = async (event) => {
	if (event.params.action !== 'callback') throw error(404);
	const raw = event.cookies.get(cookie(event, 'flow'));
	event.cookies.delete(cookie(event, 'flow'), { path: '/' });
	if (!raw || event.url.searchParams.has('error')) return move('/login?google=cancelled');
	let flow: { ticket?: unknown; returnTo?: unknown };
	try { flow = JSON.parse(raw); } catch { return move('/login?google=failed'); }
	const code = event.url.searchParams.get('code');
	const state = event.url.searchParams.get('state');
	if (!flow || typeof flow.ticket !== 'string' || !code || code.length > 4096 || !state || state.length !== 43) return move('/login?google=failed');
	const result = await upstream(event, 'internal/google/finish', { ticket: flow.ticket, code, state });
	if (!result?.ok) {
		const reason = result?.data.code;
		return move('/login?google=' + (reason === 'existing_sign_in_method' || reason === 'register_first' || reason === 'email_verification_required' ? reason : 'failed'));
	}
	const returnTo = localReturnPath(flow.returnTo);
	if (result.data.mfaRequired === true && typeof result.data.challengeToken === 'string') {
		event.cookies.set(cookie(event, 'mfa'), result.data.challengeToken, { ...transient(!isLocalhost(event.url.hostname)), maxAge: 300 });
		return move('/login?google=mfa' + (returnTo ? `&redirect=${encodeURIComponent(returnTo)}` : ''));
	}
	if (!consumeSession(event, result.data)) return move('/login?google=failed');
	return move(returnTo ?? (result.data.role === 'Educator' ? '/studio/courses' : '/app'));
};
