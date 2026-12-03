import { APP_ORIGIN, expect, test } from './fixtures';

test('Google is visibly optional and non-local account methods are not silently linked', async ({ anonymousPage: page }) => {
	await page.goto('/login?google=existing_sign_in_method');
	await expect(page.getByRole('button', { name: 'Continue with Google' })).toBeDisabled();
	await expect(page.getByText('Google sign-in is unavailable on this site. Use email instead.')).toBeVisible();
	await expect(page.getByRole('alert')).toContainText('accounts were not linked');
	await expect(page.getByRole('button', { name: 'Sign in', exact: true })).toBeEnabled();
	await page.route('**/api/auth/providers', route => route.fulfill({ json: { googleOrigin: APP_ORIGIN } }));
	await page.goto('/register');
	await page.getByRole('radio', { name: /Teach/ }).check();
	await expect(page.getByRole('button', { name: 'Continue with Google' })).toBeEnabled();
	await expect(page.locator('form[action="/auth/google/start"] input[name="intent"]')).toHaveValue('Educator');
	const provider = 'https://accounts.google.com/o/oauth2/v2/auth?state=test-only';
	await page.route('**/auth/google/start', route => {
		expect(route.request().method()).toBe('POST');
		expect(Object.fromEntries(new URLSearchParams(route.request().postData() ?? ''))).toEqual({ intent: 'Educator', returnTo: '' });
		return route.fulfill({ json: { authorizeUrl: provider } });
	});
	await page.route('https://accounts.google.com/**', route => route.fulfill({ contentType: 'text/html', body: 'Offline provider fixture' }));
	await page.getByRole('button', { name: 'Continue with Google' }).click();
	await expect(page).toHaveURL(provider);
});

test('a new authenticated educator can skip organization profile setup and reopen a private draft', async ({ anonymousPage: page }) => {
	const workspace = { id: '12300000-0000-4000-8000-000000000001', name: 'Field Lab', slug: 'field-lab-123', type: 'Organization', role: 'Owner', status: 'Draft' };
	let signedIn = false, configured = false;
	const drafts: Array<{ id: string; courseId: string; title: string; description: string }> = [];
	await page.route('**/api/auth/me', route => signedIn ? route.fulfill({ json: {
		id: 'new-educator', name: 'Teacher', email: 'teacher@example.test', role: 'Learner', roles: ['Learner'], accountType: 'Educator',
		educatorVerificationRequired: true, educatorOnboardingRequired: !configured, earlyAccessWorkspaceId: configured ? workspace.id : null,
		workspaces: configured ? [workspace] : [], studioFeatures: { unifiedAuthoring: true, assetUploads: false, publicPresence: true }
	} }) : route.fulfill({ status: 401, json: {} }));
	await page.route('**/api/auth/login', route => { signedIn = true; return route.fulfill({ json: {} }); });
	await page.route('**/api/workspaces/applications/onboard', route => {
		expect(route.request().postDataJSON()).toEqual({ type: 'Organization', displayName: workspace.name });
		configured = true;
		return route.fulfill({ status: 201, json: { workspaceId: workspace.id } });
	});
	await page.route('**/api/studio/courses/early-access', route => {
		if (route.request().method() === 'GET') return route.fulfill({ json: drafts });
		const body = route.request().postDataJSON();
		expect(Object.keys(body).sort()).toEqual(['clientRequestId', 'description', 'title']);
		const draft = { id: 'early-project', courseId: 'early-course', title: body.title, description: body.description };
		drafts.push(draft); return route.fulfill({ status: 201, json: draft });
	});
	await page.goto('/login');
	await page.getByLabel('Email address').fill('teacher@example.test');
	await page.getByLabel('Password', { exact: true }).fill('local-test-password');
	await page.getByRole('button', { name: 'Sign in', exact: true }).click();
	await expect(page).toHaveURL(/\/onboarding\/educator$/);
	await page.getByRole('radio', { name: /Organization/ }).check();
	await page.getByLabel(/Workspace name/).fill(workspace.name);
	await expect(page.getByRole('button', { name: 'Configure my organization site' })).toBeEnabled();
	await page.getByRole('button', { name: 'Skip profile and create a draft' }).click();
	await expect(page).toHaveURL(/\/studio\/create$/);
	await page.getByLabel('Course title').fill('First draft');
	await page.getByLabel('Description').fill('Work in progress');
	await page.getByRole('button', { name: 'Create private draft' }).click();
	await expect(page.getByRole('status')).toHaveText('Private draft saved.');
	await page.reload();
	await page.getByRole('button', { name: 'First draft' }).click();
	await expect(page.getByLabel('Description')).toHaveValue('Work in progress');
	await expect(page.getByRole('link', { name: 'Draft profile or site' })).toHaveAttribute('href', '/studio/site');
	await expect(page.getByRole('button', { name: /publish/i })).toHaveCount(0);
});

test('Google callback without a browser transaction never sets a session; sign-in initiation requires this origin', async ({ request }) => {
	const callback = await request.get('/auth/google/callback?code=unused&state=missing', { maxRedirects: 0 });
	expect(callback.status()).toBe(303);
	expect(callback.headers().location).toBe('/login?google=cancelled');
	expect(callback.headers()['set-cookie'] ?? '').not.toContain('witforge-session=');
	expect(callback.headers()['referrer-policy']).toBe('no-referrer');
	const start = await request.post('/auth/google/start', { form: { intent: 'Educator' }, headers: { origin: 'https://different.example' }, maxRedirects: 0 });
	expect(start.status()).toBe(403);
	const internal = await request.post('/api/internal/google/finish', { data: {} });
	expect(internal.status()).toBe(404);
});

test('a preapproved first-time owner can skip directly to the three normal authoring methods', async ({ educatorPage: page }) => {
	let approved = false;
	const workspace = { id: '12300000-0000-4000-8000-000000000001', name: 'Pilot', slug: 'pilot-123', type: 'Individual', status: 'Verified', role: 'Owner' };
	await page.route('**/api/auth/me', route => route.fulfill({ json: { id: 'early-pilot', name: 'Pilot', email: 'pilot@example.test', accountType: 'Educator',
		role: approved ? 'Educator' : 'Learner', roles: approved ? ['Learner', 'Educator'] : ['Learner'], workspaces: approved ? [workspace] : [],
		educatorVerificationRequired: !approved, educatorOnboardingRequired: !approved, earlyAccessWorkspaceId: null,
		studioFeatures: { unifiedAuthoring: true, assetUploads: false, publicPresence: true } } }));
	await page.route('**/api/workspaces/applications/onboard', route => { approved = true; return route.fulfill({ status: 201, json: { workspaceId: workspace.id } }); });
	await page.route('**/api/skills/early-pilot', route => route.fulfill({ json: { categories: [], overallImprovement: 0 } }));
	await page.goto('/onboarding/educator');
	await page.getByRole('button', { name: 'Skip profile and create a draft' }).click();
	await expect(page).toHaveURL(/\/studio\/create$/);
	for (const path of ['manual', 'materials', 'ai']) await expect(page.locator(`main.method-shell a[href="/studio/create/${path}"]`)).toBeVisible();
});
