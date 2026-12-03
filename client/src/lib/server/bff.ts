import { createHmac, randomBytes } from 'node:crypto';
import { env } from '$env/dynamic/private';
import { error, type RequestEvent } from '@sveltejs/kit';

export const SESSION_COOKIE = '__Host-witforge-session';
export const DEV_SESSION_COOKIE = 'witforge-session';
export const CSRF_COOKIE = 'witforge-csrf';
export const isLocalhost = (host: string) => ['localhost', '127.0.0.1', '[::1]'].includes(host);
export type SiteClass = 'App' | 'Auth' | 'Public';

export function signBffRequest(event: RequestEvent, headers: Headers, target: URL, method: string, site: SiteClass,
	sessionToken = '', workspace = '', csrf = ''): void {
	headers.set('x-witforge-host', event.url.hostname);
	headers.set('x-witforge-site', site);
	const secret = env.BFF_INTERNAL_SECRET;
	if (!secret || secret.length < 32) {
		if (sessionToken) throw error(503, 'The session gateway is not configured');
		return;
	}
	const timestamp = Math.floor(Date.now() / 1000).toString();
	const nonce = randomBytes(18).toString('base64url');
	let address = 'unknown';
	try { address = event.getClientAddress(); } catch { /* Not available on every adapter. */ }
	const clientKey = createHmac('sha256', secret).update(`client:${address}`).digest('base64url');
	const canonical = [method.toUpperCase(), target.pathname + target.search, timestamp, nonce,
		event.url.hostname.toLowerCase(), site, workspace, clientKey, sessionToken].join('\n');
	headers.set('x-witforge-client-key', clientKey);
	headers.set('x-witforge-timestamp', timestamp);
	headers.set('x-witforge-nonce', nonce);
	headers.set('x-witforge-signature', createHmac('sha256', secret).update(canonical).digest('base64url'));
	if (sessionToken) headers.set('x-witforge-session', sessionToken);
	if (workspace) headers.set('x-witforge-workspace', workspace);
	if (csrf) headers.set('x-csrf-token', csrf);
}

export function setSessionCookies(event: RequestEvent, sessionToken: string, csrfToken: string, dev: boolean): void {
	const options = { path: '/', httpOnly: true, secure: !dev, sameSite: 'lax', maxAge: 60 * 60 * 12 } as const;
	event.cookies.set(dev ? DEV_SESSION_COOKIE : SESSION_COOKIE, sessionToken, options);
	event.cookies.set(CSRF_COOKIE, csrfToken, { ...options, httpOnly: false });
	event.cookies.delete(dev ? 'witforge-legacy' : '__Host-witforge-legacy', { path: '/' });
}
