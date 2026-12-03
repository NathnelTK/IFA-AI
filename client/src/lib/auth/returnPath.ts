export function localReturnPath(value: unknown): string | null {
	if (typeof value !== 'string' || value.length > 1500 || !value.startsWith('/') || value.startsWith('//') || /[\\\u0000-\u001f\u007f]/u.test(value)) return null;
	const url = new URL(value, 'https://local.invalid');
	return url.origin === 'https://local.invalid' && !url.pathname.startsWith('//') ? url.pathname + url.search + url.hash : null;
}
