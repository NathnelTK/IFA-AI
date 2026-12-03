import type { Page } from '@playwright/test';
import { APP_ORIGIN, CANVAS_COURSE_ID as courseId, expect, test } from './fixtures';

const projectId = '22222222-2222-4222-8222-222222222222';
const workspaceId = '00000000-0000-4000-8000-000000000001';
const title = 'A first workshop';
const solo = { id: workspaceId, name: 'Ada Studio', slug: 'ada', type: 'Individual', role: 'Owner', status: 'Verified' };

async function workspace(page: Page, workspaces = [solo], unifiedAuthoring = true) {
  await page.route('**/api/auth/me', route => route.fulfill({ json: {
    id: 'educator-e2e', name: 'Ada Educator', role: 'Educator', roles: ['Educator'], workspaces,
    studioFeatures: { unifiedAuthoring, publicPresence: true, assetUploads: true }
  } }));
}

async function mockDraft(page: Page, id = projectId, initialState = 'Reviewing') {
  let state = initialState;
  await page.route(`**/api/studio/courses/${id}/status`, route => route.fulfill({ json: { id: projectId, courseId, title, state, version: state === initialState ? 1 : 2 } }));
  await page.route(`**/api/studio/courses/${projectId}/approve`, route => { state = 'Generating'; return route.fulfill({ json: { state } }); });
  let content = '';
  await page.route(`**/api/courses/${courseId}`, route => route.fulfill({ json: { id: courseId, workspaceId, title, isOwner: true, isPublished: false,
    modules: [{ id: 'intro', moduleNumber: 1, title: 'Introduction', summary: '', estimatedHours: 1, quizzes: [],
      lessons: [{ id: 'welcome', lessonNumber: 1, title: 'Welcome', contentMarkdown: content, readingTimeMinutes: 5 }] }], learningObjectives: [] } }));
  await page.route(`**/api/educator/courses/${courseId}/modules/intro`, route => {
    content = route.request().postDataJSON().lessons[0].content;
    return route.fulfill({ json: { success: true } });
  });
}

for (const [mode, action, apiMode] of [
  ['manual', 'Start editing curriculum', 'Manual'], ['materials', 'Save draft and analyze sources', 'Materials'], ['ai', 'Generate curriculum draft', 'Prompt']
] as const) {
  test(`${mode} creates one draft and opens its real curriculum in place`, async ({ educatorPage: page }) => {
    await workspace(page);
    await mockDraft(page, projectId, mode === 'ai' ? 'AwaitingApproval' : 'Reviewing');
    const requests: Array<Record<string, any>> = [];
    await page.route('**/api/studio/courses', route => {
      requests.push(route.request().postDataJSON());
      return route.fulfill({ status: 201, json: { id: projectId, courseId, title } });
    });
    await page.goto(`/studio/create/${mode}`);
    await expect(page.getByRole('heading', { name: 'Course Studio & Curriculum' })).toBeVisible();
    await expect(page.getByText('This course belongs to your individual teaching workspace.')).toBeVisible();
    await page.getByLabel(/^Course title/i).fill(title);
    if (mode === 'materials') {
      const files = [{ name: 'clip.mp4', mimeType: 'video/mp4' }, { name: 'diagram.png', mimeType: 'image/png' }, { name: 'notes.pdf', mimeType: 'application/pdf' }];
      let count = 0;
      await page.route('**/api/assets/uploads', route => {
        expect(route.request().postDataJSON()).toMatchObject({ workspaceId, purpose: 'CourseMaterial', fileName: files[count].name });
        const id = ++count;
        return route.fulfill({ json: { uploadSessionId: `upload-${id}`, uploadUrl: `${APP_ORIGIN}/test-storage/${id}`, multipart: false } });
      });
      await page.route('**/test-storage/*', route => route.fulfill({ status: 200, body: '' }));
      await page.route('**/api/assets/uploads/*/complete', route => route.fulfill({ json: { id: `asset-${count}`, status: 'Quarantined' } }));
      await page.route('**/api/assets/asset-*', route => route.fulfill({ json: { status: 'Clean' } }));
      await page.getByLabel('Add files to Module 1').setInputFiles(files.map(file => ({ ...file, buffer: Buffer.from('browser test fixture') })));
      await expect(page.getByRole('button', { name: 'Waiting for uploads…' })).toBeDisabled();
      await expect(page.getByRole('button', { name: 'Remove notes.pdf' })).toBeVisible({ timeout: 20000 });
    }
    if (mode === 'ai') await page.getByLabel(/Blueprint brief/).fill('Teach a beginner to structure their first course.');
    await page.getByRole('button', { name: action }).click();
    await expect(page).toHaveURL(`${APP_ORIGIN}/studio/create/${mode}?draft=${projectId}`);
    await expect(page.getByRole('button', { name: 'Add Module', exact: true })).toBeEnabled();
    expect(requests).toHaveLength(1);
    expect(requests[0]).toMatchObject({ mode: apiMode, title, workspaceId, clientRequestId: expect.any(String) });
    if (mode === 'materials') expect(requests[0].materialModules).toEqual([{ moduleKey: expect.any(String), title: 'Module 1', sourceUrls: [], assetIds: ['asset-1', 'asset-2', 'asset-3'] }]);
    if (mode === 'manual') {
      await page.getByRole('button', { name: /Module 1: Introduction/ }).click();
      await page.getByLabel('Paragraph block content').fill('Describe one skill your learner can demonstrate.');
      await page.getByRole('button', { name: 'Save Module Changes' }).click();
      await expect(page.getByRole('status')).toContainText('Module changes saved.');
    }
    if (mode === 'ai') {
      await page.getByRole('button', { name: 'Approve outline and generate lessons' }).click();
      await expect(page.getByRole('button', { name: 'Add Module', exact: true })).toBeDisabled();
    }
    await page.reload();
    await expect(page.getByRole('heading', { name: title })).toBeVisible();
    if (mode === 'manual') {
      await page.getByRole('button', { name: /Module 1: Introduction/ }).click();
      await expect(page.getByLabel('Paragraph block content')).toHaveText('Describe one skill your learner can demonstrate.');
    }
    expect(requests).toHaveLength(1);
  });
}

test('a pending educator workspace is explained before any setup fields', async ({ educatorPage: page }) => {
  await workspace(page, [{ ...solo, status: 'PendingReview' }]);
  await page.goto('/studio/create/manual');
  await expect(page.getByRole('link', { name: 'View educator verification' })).toHaveAttribute('href', '/apply/educator');
  await expect(page.getByLabel(/^Course title/i)).toHaveCount(0);
});

test('inline research attaches only a chosen result to its chosen module', async ({ educatorPage: page }) => {
  await workspace(page);
  await mockDraft(page);
  let searches = 0;
  const article = 'https://example.test/paper', unused = 'https://example.test/other';
  await page.route('**/api/research?*', route => {
    searches++;
    const params = new URL(route.request().url()).searchParams;
    expect(params.get('topic')).toBe('Source evaluation');
    expect(params.has('courseId')).toBe(false);
    return route.fulfill({ json: { sources: [
      { title: 'Assigned paper', sourceType: 'Academic', url: article, snippet: 'Provider abstract', publishedYear: 2025 },
      { title: 'Unused paper', sourceType: 'Academic', url: unused }
    ] } });
  });
  const bodies: any[] = [];
  await page.route('**/api/studio/courses', route => { bodies.push(route.request().postDataJSON()); return route.fulfill({ status: 201, json: { id: projectId, courseId, title } }); });
  await page.goto('/studio/create/materials');
  await page.getByLabel(/^Course title/i).fill(title);
  await page.getByLabel(/^Websites, papers/).fill('https://example.test/intro');
  await page.getByRole('button', { name: 'Add module', exact: true }).click();
  await page.getByLabel('Module 2 title').fill('Reading lab');
  await page.getByText('Find supporting sources (optional)', { exact: true }).click();
  expect(searches).toBe(0);
  await page.getByLabel('Research topic').fill('Source evaluation');
  await page.getByRole('button', { name: 'Find sources', exact: true }).click();
  await expect(page.getByText('Provider abstract')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Attach Assigned paper' })).toBeDisabled();
  await page.getByLabel('Destination module').selectOption({ label: 'Reading lab' });
  await expect(page.getByLabel(/^Websites, papers/).nth(1)).toHaveValue('');
  await page.getByRole('button', { name: 'Attach Assigned paper' }).click();
  await expect(page.getByLabel(/^Websites, papers/).nth(1)).toHaveValue(article);
  await expect(page).toHaveURL(`${APP_ORIGIN}/studio/create/materials`);
  await page.getByRole('button', { name: 'Save draft and analyze sources' }).click();
  await expect(page).toHaveURL(`${APP_ORIGIN}/studio/create/materials?draft=${projectId}`);
  expect(bodies).toHaveLength(1);
  expect(bodies[0].materialModules.map((m: any) => [m.title, m.sourceUrls])).toEqual([['Module 1', ['https://example.test/intro']], ['Reading lab', [article]]]);
  expect(searches).toBe(1);
});

test('saved findings block the outline and publication is a separate decision', async ({ educatorPage: page }) => {
  await workspace(page);
  await mockDraft(page);
  const sources = [
    { id: 'old', title: 'Earlier policy', type: 'Website', url: 'https://example.test/earlier', status: 'Extracted', included: true, excerpt: 'Monthly review of logs.' },
    { id: 'new', title: 'Current policy', type: 'Website', url: 'https://example.test/current', status: 'Extracted', included: true, excerpt: 'Weekly review of logs.' }
  ];
  let state = 'AwaitingSourceReview';
  await page.route(`**/api/studio/courses/${projectId}/status`, route => route.fulfill({ json: {
    id: projectId, courseId, title, mode: 'Materials', state, version: state === 'AwaitingSourceReview' ? 3 : 4, isPublished: false,
    sourceReview: state === 'AwaitingSourceReview' ? { existingOutline: false, sources, conflicts: [{ id: 'conflict', kind: 'Conflict', explanation: 'The policies disagree on frequency.', sourceIds: ['old', 'new'], suggestedResolutions: ['Compare the dates.'] }] } : null,
    outline: state === 'AwaitingApproval' ? [{ id: 'lab', moduleNumber: 1, title: 'Log review', summary: 'Use the current policy.', topics: ['Review frequency'], resources: [], sourceCount: 1 }] : null
  } }));
  const reviews: any[] = [];
  await page.route(`**/api/studio/courses/${projectId}/material-review`, route => {
    reviews.push(route.request().postDataJSON()); state = 'AwaitingApproval'; return route.fulfill({ status: 202, json: { state } });
  });
  await page.route(`**/api/studio/courses/${projectId}/approve`, route => { state = 'Reviewing'; return route.fulfill({ status: 202, json: { state } }); });
  await page.goto(`/studio/create/materials?draft=${projectId}`);
  await expect(page.getByText('The policies disagree on frequency.')).toBeVisible();
  await page.getByText('Earlier policy · Website', { exact: true }).click();
  await expect(page.getByText('Monthly review of logs.')).toBeVisible();
  const build = page.getByRole('button', { name: 'Generate outline from reviewed sources' });
  await expect(build).toBeDisabled();
  await expect(page.getByRole('button', { name: /^Publish/ })).toHaveCount(0);
  await page.getByLabel('Decision for finding 1').selectOption('Exclude');
  await expect(build).toBeDisabled();
  await page.getByLabel('Source to exclude').selectOption('old');
  await build.click();
  await expect(page.getByRole('heading', { name: 'Outline preview' })).toBeVisible();
  expect(reviews).toEqual([{ version: 3, decisions: [{ conflictId: 'conflict', resolution: 'Exclude', excludeSourceId: 'old' }] }]);
  await expect(page.getByText('Review frequency')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Publish/ })).toHaveCount(0);
  await page.getByRole('button', { name: 'Approve outline and generate lessons' }).click();
  await expect(page.getByRole('heading', { name: 'Ready for educator review' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Keep as draft and return to courses' })).toBeVisible();
});

test('course poster and open-draft action resolve the same course rather than the project ID', async ({ educatorPage: page }) => {
  await page.route('**/api/studio/courses?*', route => route.fulfill({ json: [{ id: projectId, courseId, title, mode: 'Manual', state: 'Reviewing', updatedAt: '2026-01-12T00:00:00Z' }] }));
  await mockDraft(page, courseId);
  await page.goto('/studio/courses');
  for (const name of [`Open ${title}`, 'Open draft']) await expect(page.getByRole('link', { name, exact: true })).toHaveAttribute('href', `/studio/courses/${courseId}/edit`);
  await page.getByRole('link', { name: `Open ${title}`, exact: true }).click();
  await expect(page.getByRole('button', { name: 'Add Module', exact: true })).toBeEnabled();
});

test('installation without unified authoring uses manual creation without a workspace prompt', async ({ educatorPage: page }) => {
  await workspace(page, [], false);
  await page.goto('/studio/create/manual');
  await expect(page.getByRole('heading', { name: 'Create Course Manually' })).toBeVisible();
  await expect(page.getByLabel(/Course Title/)).toBeEditable();
  await expect(page.getByRole('button', { name: /Manual Setup|Template Library|AI Conversation/ })).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Change creation method' })).toHaveAttribute('href', '/studio/create');
  await expect(page.getByText(/verified teaching workspace/)).toHaveCount(0);
});

test('dark Studio uses readable curriculum surfaces and stays out of learner research', async ({ educatorPage: page }) => {
  await workspace(page);
  await mockDraft(page);
  await page.goto(`/studio/create/manual?draft=${projectId}`);
  await expect(page.getByRole('button', { name: 'Publish course' })).toBeEnabled();
  await page.getByRole('button', { name: 'Toggle theme' }).click();
  await expect(page.locator('html')).toHaveClass(/\bdark\b/);
  await expect(page.locator('.course-editor-shell')).toHaveCSS('background-color', 'rgb(23, 30, 25)');
  await expect(page.getByRole('link', { name: 'Research', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /Publish Paid/ })).toHaveCount(0);
  await page.getByRole('button', { name: /Find a Studio page/ }).click();
  await page.getByPlaceholder('Find a Studio page...').fill('research');
  await expect(page.getByText(/No results for/)).toBeVisible();
});
