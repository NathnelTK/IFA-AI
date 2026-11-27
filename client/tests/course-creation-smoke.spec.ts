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
  ['manual', 'Start editing curriculum', 'Manual'], ['materials', 'Build curriculum from materials', 'Materials'], ['ai', 'Generate curriculum draft', 'Prompt']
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
      await expect(page.getByLabel('Paragraph block content')).toHaveValue('Describe one skill your learner can demonstrate.');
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
  await expect(page.getByText(/verified teaching workspace/)).toHaveCount(0);
});
