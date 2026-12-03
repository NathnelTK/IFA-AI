import type { Locator } from '@playwright/test';
import { CANVAS_COURSE_ID as courseId, expect, test } from './fixtures';

const lesson = { id: 'lesson', lessonNumber: 1, title: 'Read the case', contentMarkdown: 'Evidence from the field.', readingTimeMinutes: 5, transcriptText: 'Field recording' };
const question = { id: 'question', prompt: 'Which source supports the claim?', options: ['Observation', 'Assumption'] };
const modules = [{ id: 'module', moduleNumber: 1, title: 'Field research', lessons: [lesson], quizzes: [{ id: 'quiz', title: 'Evidence exam', kind: 1, questions: [question] }] }];
const course = { id: courseId, title: 'Methods workshop', description: 'Study the evidence.', modules, courseAssistantEnabled: false };

// Exercise the DOM event without reading from or writing to the system clipboard.
async function expectCopy(target: Locator, prevented: boolean) {
  const result = await target.evaluate(node => {
    if (node instanceof HTMLInputElement || node instanceof HTMLTextAreaElement) node.select();
    else {
      const range = document.createRange();
      range.selectNodeContents(node);
      const selection = window.getSelection()!;
      selection.removeAllRanges();
      selection.addRange(range);
    }
    const clipboard = new DataTransfer();
    clipboard.setData('text/plain', 'original');
    const event = new ClipboardEvent('copy', { bubbles: true, cancelable: true, clipboardData: clipboard });
    node.dispatchEvent(event);
    return { prevented: event.defaultPrevented, data: clipboard.getData('text/plain') };
  });
  expect(result).toEqual({ prevented, data: 'original' });
}

for (const [name, enabled] of [['opted in', true], ['opted out', false], ['historical', undefined]] as const) {
  test(`release reader: ${name} setting respects selection, print and keyboard input`, async ({ learnerPage: page }) => {
    await page.route(`**/api/releases/course/${courseId}/mine`, route => route.fulfill({ json: {
      ...course, id: 'release', courseId, version: 1, progress: [], progressPercentage: 0, contentProtectionEnabled: enabled
    } }));
    await page.goto(`/app/courses/${courseId}/learn`);
    const material = page.getByText(lesson.contentMarkdown, { exact: true });
    const prompt = page.locator('legend', { hasText: question.prompt });
    await expect(material).toBeVisible();
    await expectCopy(material, enabled === true);
    await expectCopy(prompt, enabled === true);
    await expectCopy(page.getByRole('heading', { name: course.title }), false);
    await expect(page.getByText('Course use only.', { exact: true })).toHaveCount(enabled ? 2 : 0);

    const search = page.getByRole('searchbox', { name: 'Search transcript' });
    await search.fill('Field');
    await expectCopy(search, false);
    const radio = page.getByRole('radio', { name: 'Observation' });
    await radio.focus();
    await radio.press('Space');
    await expect(radio).toBeChecked();
    await radio.press('ArrowDown');
    await expect(page.getByRole('radio', { name: 'Assumption' })).toBeChecked();

    await page.emulateMedia({ media: 'print' });
    if (enabled) {
      await expect(material).toBeHidden();
      await expect(prompt).toBeHidden();
    } else {
      await expect(material).toBeVisible();
      await expect(prompt).toBeVisible();
    }
    await expect(page.getByRole('heading', { name: course.title })).toBeVisible();
  });
}

test('legacy reader: only marked lesson, exam and assignment material is restricted', async ({ learnerPage: page }) => {
  await page.route(`**/api/courses/${courseId}`, route => route.fulfill({ json: {
    ...course, visibility: 'Public', isPublished: true, enrollmentStatus: 'Active', hasContentAccess: true, contentProtectionEnabled: true
  } }));
  await page.route(`**/api/community/courses/${courseId}/reviews`, route => route.fulfill({ json: { rating: 0, reviews: [] } }));
  await page.route(`**/api/courses/${courseId}/assignments`, route => route.fulfill({ json: [{ id: 'task', title: 'Case report', instructionsMarkdown: 'Cite the field notes.', maxScore: 5 }] }));
  await page.goto(`/courses/${courseId}`);
  await page.getByRole('button', { name: /Read the case/ }).click();
  const material = page.getByText(lesson.contentMarkdown, { exact: true });
  await expectCopy(material, true);
  await page.emulateMedia({ media: 'print' });
  await expect(material).toBeHidden();
  await expect(page.getByText(/omitted from print at the educator/)).toBeVisible();
  await page.emulateMedia({ media: 'screen' });
  await page.getByRole('button', { name: 'Back to course' }).click();
  await page.getByRole('button', { name: /Evidence exam/ }).click();
  await expectCopy(page.getByRole('heading', { name: /Which source/ }), true);
  const answer = page.getByRole('button', { name: 'Observation' });
  await answer.focus();
  await answer.press('Enter');
  await expect(answer).toHaveAttribute('aria-pressed', 'true');
  await page.getByRole('button', { name: 'Back to course' }).click();
  await page.getByRole('button', { name: 'Assignments', exact: true }).click();
  await expectCopy(page.getByText('Cite the field notes.'), true);
  const response = page.getByLabel('Submit Your Work / Solution');
  await response.fill('My own notes');
  await expectCopy(response, false);
  await page.emulateMedia({ media: 'print' });
  await expect(page.getByText('Cite the field notes.')).toBeHidden();
  await expect(response).toBeVisible();
});

test('educator settings: off by default, explicit opt-in and opt-out survive reload', async ({ educatorPage: page }) => {
  let enabled = false;
  await page.route(`**/api/studio/courses/${courseId}/status`, route => route.fulfill({ json: { id: courseId, courseId, title: course.title, state: 'Reviewing', version: 1 } }));
  await page.route(`**/api/courses/${courseId}`, route => route.fulfill({ json: {
    ...course, modules: [], isOwner: true, isPublished: false, contentProtectionEnabled: enabled
  } }));
  await page.route(`**/api/educator/courses/${courseId}/branding`, route => {
    enabled = route.request().postDataJSON().contentProtectionEnabled;
    return route.fulfill({ json: { id: courseId } });
  });
  await page.goto(`/studio/courses/${courseId}/edit`);
  const settings = page.getByRole('button', { name: 'Details & Settings', exact: true });
  const toggle = page.getByRole('checkbox', { name: 'Discourage copying and printing' });
  const save = page.getByRole('button', { name: 'Save Details & Settings' });
  await settings.click();
  await expect(toggle).not.toBeChecked();
  await expect(toggle).toHaveAccessibleDescription(/cannot prevent screenshots/i);
  for (const value of [true, false]) {
    await toggle.setChecked(value);
    await save.click();
    await expect(page.getByText('Course details and settings saved.', { exact: true })).toBeVisible();
    await expect(save).toBeDisabled();
    expect(enabled).toBe(value);
    await page.reload();
    await settings.click();
    await expect(toggle).toBeChecked({ checked: value });
  }
});
