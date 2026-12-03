import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import type { OrganizationPageDraft, OrganizationSiteDraft } from '../src/lib/publicPresence';

const solo = { id: '00000000-0000-4000-8000-000000000002', name: 'Ada Solo', slug: 'ada-solo', type: 'Individual', role: 'Owner', status: 'Verified' };
const org = { ...solo, id: '00000000-0000-4000-8000-000000000001', name: 'Field Lab', slug: 'field-lab', type: 'Organization', role: 'Admin' };
const management = (id: string) => `**/api/site-management/workspaces/${id}`;

async function session(page: Page, workspaces: typeof solo[], publicPresence = true) {
	await page.route('**/api/auth/me', (route) => route.fulfill({ json: {
		id: 'educator-e2e', name: 'Ada Educator', email: 'ada.educator@example.test', role: 'Educator', roles: ['Educator'], workspaces,
		studioFeatures: { unifiedAuthoring: true, assetUploads: true, publicPresence }
	} }));
}

test('individual owner edits, publishes and takes down one profile', async ({ educatorPage: page }) => {
	await session(page, [solo]);
	const root = management(solo.id);
	let profile = {
		slug: 'ada-solo', displayName: 'Ada Solo', headline: 'Field educator', bio: 'Learning outdoors',
		photoAssetId: '00000000-0000-4000-8000-000000000005', expertiseJson: '["Geology"]',
		linksJson: '[{"label":"Atlas","url":"https://example.org/atlas"}]', themeJson: '{"layout":"Minimal","custom":"retain"}', isPublished: false
	};
	await page.route(`${root}/presence`, (route) => route.fulfill({ json: { kind: 'Educator', profile } }));
	await page.route(`${root}/educator-profile`, (route) => {
		const fields = route.request().postDataJSON();
		profile = { ...profile, ...fields, slug: fields.slug.toLowerCase().replaceAll(' ', '-') };
		return route.fulfill({ json: profile });
	});
	for (const action of ['publish', 'unpublish']) {
		await page.route(`${root}/educator-profile/${action}`, (route) => {
			profile.isPublished = action === 'publish';
			return route.fulfill({ status: 204 });
		});
	}
	await page.goto('/studio/site');
	const sidebar = page.getByRole('complementary', { name: 'Studio navigation' });
	await expect(sidebar.getByRole('link', { name: 'Studio settings' })).toHaveCount(1);
	await expect(sidebar.getByRole('link', { name: 'Public profile' })).toBeVisible();
	await expect(sidebar.getByRole('link', { name: 'Team & roles' })).toHaveCount(0);
	await expect(page.getByText('Custom domain', { exact: true })).toHaveCount(0);
	await expect(page.getByLabel('Link title 1')).toHaveValue('Atlas');
	await page.getByLabel('About your teaching').fill('I teach field methods through open research.');
	await page.getByRole('button', { name: 'Add work link' }).click();
	await page.getByLabel('Link title 2').fill('Field notes');
	await page.getByLabel('Link URL 2').fill('https://example.org/notes');
	await page.getByRole('button', { name: 'Save draft' }).click();
	await expect(page.getByRole('status')).toContainText('not public yet');
	expect(profile.photoAssetId).toBe('00000000-0000-4000-8000-000000000005');
	expect(JSON.parse(profile.themeJson)).toMatchObject({ layout: 'Minimal', custom: 'retain' });
	expect(JSON.parse(profile.linksJson)).toHaveLength(2);
	await page.reload();
	await expect(page.getByLabel('Link title 2')).toHaveValue('Field notes');
	await page.getByLabel('Public profile URL').fill('Ada Field');
	await page.getByRole('button', { name: 'Publish', exact: true }).click();
	const published = page.getByRole('link', { name: 'Open published profile' });
	await expect(published).toHaveAttribute('href', '/e/ada-field');
	await page.getByLabel('Public profile URL').fill('unsaved');
	await expect(published).toHaveAttribute('href', '/e/ada-field');
	await page.getByRole('button', { name: 'Unpublish profile' }).click();
	await expect(published).toHaveCount(0);
	await expect(page.getByRole('button', { name: 'Save draft' })).toBeVisible();
	await page.goto('/studio/team');
	await expect(page.getByRole('heading', { name: 'Team management is for organizations' })).toBeVisible();
	await expect(page.getByRole('button', { name: 'Send invitation' })).toHaveCount(0);
});

test('switching workspaces isolates edits and preserves a populated organization site', async ({ educatorPage: page }) => {
	await session(page, [solo, org]);
	await page.route(`${management(solo.id)}/presence`, (route) => route.fulfill({ json: { kind: 'Educator', profile: null } }));
	const site = { slug: 'field-lab', name: 'Field Lab', logoAssetId: 'existing-logo', themeJson: '{"brand":"original"}', seoJson: '{"description":"Organization story"}', isPublished: true };
	const pages = [
		{ pageType: 'Home', title: 'Welcome', navigationOrder: 3, isVisible: true, schemaJson: '{"sections":[{"type":"hero","heading":"Field notes","subheading":"Organization headline"},{"type":"richText","body":"Existing content"}]}' },
		{ pageType: 'Courses', title: 'Browse', navigationOrder: 4, isVisible: true, schemaJson: '{"sections":[{"type":"courseGrid"}]}' }
	];
	const root = management(org.id);
	await page.route(`${root}/presence`, (route) => route.fulfill({ json: { kind: 'Organization', site, pages } }));
	await page.route(`${root}/organization-site`, (route) => {
		const body = route.request().postDataJSON();
		expect(body).toMatchObject({ name: 'Field Lab', logoAssetId: site.logoAssetId, seoJson: site.seoJson });
		expect(JSON.parse(body.themeJson)).toHaveProperty('brand', 'original');
		return route.fulfill({ json: { ...site, ...body } });
	});
	const written: typeof pages = [];
	await page.route(`${root}/organization-site/pages`, (route) => {
		written.push(route.request().postDataJSON());
		return route.fulfill({ json: written.at(-1) });
	});
	await page.goto('/studio/site');
	await page.getByLabel('About your teaching').fill('Unsaved personal text');
	await page.getByLabel('Active workspace').selectOption(org.id);
	await expect(page.getByRole('link', { name: 'Team & roles' })).toBeVisible();
	await expect(page.getByLabel('About your teaching')).toHaveCount(0);
	await expect(page.getByLabel('Headline')).toHaveValue('Organization headline');
	await expect(page.getByRole('link', { name: 'Open published organization site' })).toHaveAttribute('href', '/org/field-lab');
	await page.getByLabel('Headline').fill('New public headline');
	await page.getByRole('button', { name: 'Save changes' }).click();
	await expect(page.getByRole('status')).toContainText('Public changes saved');
	expect(written).toHaveLength(1);
	expect(written[0]).toMatchObject({ pageType: 'Home', title: 'Welcome', navigationOrder: 3 });
	expect(JSON.parse(written[0].schemaJson).sections).toEqual([{ type: 'hero', heading: 'Field notes', subheading: 'New public headline' }, { type: 'richText', body: 'Existing content' }]);
	await page.getByLabel('Active workspace').selectOption(solo.id);
	await expect(page.getByLabel('Headline')).toHaveValue('');
	await expect(page.getByLabel('About your teaching')).toHaveValue('');
	await expect(page.getByRole('link', { name: /Open published/ })).toHaveCount(0);
});

test('direct management routes do not request data for instructors or suspended workspaces', async ({ educatorPage: page }) => {
	await session(page, [{ ...org, role: 'Instructor' }, { ...solo, status: 'Suspended' }]);
	await page.goto('/studio/team');
	await expect(page.getByText('Only owners and admins of a verified organization can manage its team.')).toBeVisible();
	await expect(page.getByRole('button', { name: 'Send invitation' })).toHaveCount(0);
	await page.goto('/studio/site');
	await expect(page.getByRole('link', { name: 'Organization site' })).toHaveCount(0);
	await page.getByLabel('Active workspace').selectOption(solo.id);
	await expect(page.getByText(/Select a verified individual or organization workspace/)).toBeVisible();
	await expect(page.getByLabel('About your teaching')).toHaveCount(0);
	await expect(page.getByRole('link', { name: 'Public profile' })).toHaveCount(0);
});

test('new organization can write distinct pages, publish them, and edit just one after reloading', async ({ educatorPage: page }) => {
	await session(page, [org]);
	const root = management(org.id);
	let site: OrganizationSiteDraft | null = null;
	const pages = new Map<string, OrganizationPageDraft>();
	const writes: string[] = [];
	await page.route(`${root}/presence`, (route) => route.fulfill({ json: { kind: 'Organization', site, pages: [...pages.values()] } }));
	await page.route(`${root}/organization-site`, (route) => {
		site = { ...route.request().postDataJSON(), isPublished: site?.isPublished ?? false };
		return route.fulfill({ json: site });
	});
	await page.route(`${root}/organization-site/pages`, (route) => {
		const draft: OrganizationPageDraft = route.request().postDataJSON();
		writes.push(draft.pageType);
		pages.set(draft.pageType, draft);
		return route.fulfill({ json: draft });
	});
	await page.route(`${root}/organization-site/publish`, (route) => {
		expect([...pages.keys()]).toEqual(['Home', 'About', 'Courses', 'Instructors']);
		site!.isPublished = true;
		return route.fulfill({ status: 204 });
	});
	await page.goto('/studio/site');
	const editor = page.getByRole('region', { name: 'Site pages' });
	const bodies = { Home: 'Welcome to our field station.', About: 'Our school studies alpine watersheds.', Courses: 'Start with the sampling workshop.' };
	for (const [name, body] of Object.entries(bodies)) {
		await editor.getByRole('button', { name, exact: true }).click();
		await editor.getByLabel('Page heading').fill(`${name}: Field Lab`);
		await editor.getByLabel('Page text').fill(body);
	}
	await editor.getByRole('button', { name: 'Instructors' }).click();
	await expect(editor.getByRole('link', { name: 'Manage team and invitations' })).toHaveAttribute('href', '/studio/team');
	await expect(page.getByText(/custom domain/i)).toHaveCount(0);
	await page.getByRole('button', { name: 'Publish', exact: true }).click();
	await expect(page.getByRole('link', { name: 'Open published organization site' })).toHaveAttribute('href', '/org/field-lab');
	for (const [name, body] of Object.entries(bodies)) {
		const draft = pages.get(name)!;
		expect(draft.isVisible).toBe(true);
		expect(JSON.parse(draft.schemaJson).sections).toContainEqual({ type: 'richText', body });
	}
	expect(JSON.parse(pages.get('Courses')!.schemaJson).sections).toContainEqual({ type: 'courseGrid', heading: 'Published courses' });
	expect(JSON.parse(pages.get('Instructors')!.schemaJson).sections).toContainEqual({ type: 'instructorGrid', heading: 'Teaching team' });
	await page.reload();
	await editor.getByRole('button', { name: 'About', exact: true }).click();
	await expect(editor.getByLabel('Page text')).toHaveValue(bodies.About);
	await editor.getByLabel('Navigation title').fill('Our story');
	await editor.getByLabel('Navigation order').fill('6');
	await page.getByRole('button', { name: 'Save changes' }).click();
	await expect(page.getByRole('status')).toContainText('Public changes saved');
	expect(writes).toEqual(['Home', 'About', 'Courses', 'Instructors', 'About']);
	expect(pages.get('About')).toMatchObject({ title: 'Our story', navigationOrder: 6, isVisible: true });
});

test('a disabled public presence feature never opens an empty editor', async ({ educatorPage: page }) => {
	await session(page, [solo], false);
	await page.goto('/studio/site');
	await expect(page.getByText('Public presence is not enabled for this deployment.')).toBeVisible();
	await expect(page.getByRole('button', { name: 'Save draft' })).toHaveCount(0);
});

test('onboarding owner can save a private organization site without public URL, team or publish controls', async ({ educatorPage: page }) => {
	const workspace = { ...org, role: 'Owner', status: 'Draft' };
	await page.route('**/api/auth/me', (route) => route.fulfill({ json: {
		id: 'new-educator', name: 'New educator', role: 'Learner', accountType: 'Educator', roles: ['Learner'],
		educatorVerificationRequired: true, earlyAccessWorkspaceId: workspace.id, workspaces: [workspace],
		studioFeatures: { unifiedAuthoring: true, publicPresence: true, assetUploads: false }
	} }));
	const root = management(workspace.id);
	await page.route(`${root}/presence`, (route) => route.fulfill({ json: { kind: 'Organization', site: null, pages: [] } }));
	await page.route(`${root}/organization-site`, (route) => {
		const body = route.request().postDataJSON();
		expect(body.slug).toBe(workspace.slug);
		return route.fulfill({ json: { ...body, isPublished: false } });
	});
	const saved: string[] = [];
	await page.route(`${root}/organization-site/pages`, (route) => {
		const body = route.request().postDataJSON();
		saved.push(body.pageType);
		return route.fulfill({ json: body });
	});
	await page.goto('/studio/site');
	await expect(page.getByText(/These changes are private/)).toBeVisible();
	await expect(page.getByLabel('Organization site URL')).toHaveCount(0);
	await expect(page.getByRole('button', { name: 'Publish', exact: true })).toHaveCount(0);
	await page.getByRole('button', { name: 'Instructors', exact: true }).click();
	await expect(page.getByRole('link', { name: 'Manage team and invitations' })).toHaveCount(0);
	await page.getByRole('button', { name: 'Save draft' }).click();
	await expect(page.getByRole('status')).toContainText('not public yet');
	expect(saved).toEqual(['Home', 'About', 'Courses', 'Instructors']);
});
