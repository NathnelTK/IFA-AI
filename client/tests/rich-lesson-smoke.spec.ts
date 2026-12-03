import type { Page } from '@playwright/test';
import { blockSource, joinLessonBlocks, parseLessonBlocks } from '../src/lib/components/studio/lessonBlocks';
import { CANVAS_COURSE_ID as courseId, expect, test } from './fixtures';

const moduleId = 'mod-formatting';
const lessonTitle = 'Working with evidence';
const resource = '/api/assets/33333333-3333-4333-8333-333333333333/download';
const untouched = '\r\n\r\n~~~js\r\nconst first = 1;\r\n\r\nconst second = 2;\r\n~~~\r\n\r\n> An existing quotation.\r\n\r\n[Download: Original notes](' + resource + ')\r\n';

test('legacy block types and references have a lossless Markdown round trip', () => {
  const raw = `\r\n## Heading\r\nAn inline [reference][notes].\r\n\r\n[notes]: https://example.test/notes\r\n\r\n![Diagram](${resource})\r\n\r\n[Visit](https://example.test)${untouched}`;
  const { prefix, blocks, links } = parseLessonBlocks(raw);
  expect(blocks.map(b => b.type)).toEqual(['Heading', 'Paragraph', 'Image', 'Link', 'Code', 'Quote', 'Download']);
  expect(links.notes.href).toBe('https://example.test/notes');
  expect(joinLessonBlocks(prefix, blocks)).toBe(raw);
  blocks[0].body = 'Updated heading'; blocks[0].source = blockSource(blocks[0]);
  expect(joinLessonBlocks(prefix, blocks)).toBe(raw.replace('## Heading', '## Updated heading'));
});

async function draft(page: Page, initial: string) {
  const state = { saved: initial, release: '', saves: 0 };
  await page.route(`**/api/studio/courses/${courseId}/status`, r => r.fulfill({ json: { id: courseId, courseId, title: 'Evidence', mode: 'Manual', state: 'Reviewing', version: 1 } }));
  await page.route(`**/api/courses/${courseId}`, r => r.fulfill({ json: {
    id: courseId, title: 'Evidence', category: 'Research', description: 'A short lesson.', hasContentAccess: true,
    isOwner: true, isPublished: !!state.release, learningObjectives: [], courseAssistantEnabled: false,
    modules: [{ id: moduleId, moduleNumber: 1, title: 'Sources', summary: '', estimatedHours: 1, quizzes: [], lessons: [{ id: 'evidence', lessonNumber: 1, title: lessonTitle, contentMarkdown: state.saved, summary: '', readingTimeMinutes: 5 }] }]
  } }));
  await page.route(`**/api/educator/courses/${courseId}/modules/${moduleId}`, r => {
    state.saves++; state.saved = r.request().postDataJSON().lessons[0].content;
    return r.fulfill({ json: {} });
  });
  await page.route(`**/api/educator/courses/${courseId}/publish`, r => { state.release = state.saved; return r.fulfill({ json: {} }); });
  await page.route(`**/api/community/courses/${courseId}/reviews`, r => r.fulfill({ json: { rating: 0, reviews: [] } }));
  await page.goto(`/studio/courses/${courseId}/edit`);
  await page.getByRole('button', { name: /Module 1: Sources/ }).click();
  return state;
}

test('visual formatting survives module save, reopen, publish and saved Canvas preview without rewriting neighboring Markdown', async ({ educatorPage: page }) => {
  const state = await draft(page, `## Lesson goals\r\n\r\nReview the **source**.${untouched}`);
  const editor = page.getByRole('textbox', { name: 'Paragraph block content' });
  await expect(editor.locator('strong')).toHaveText('source');
  await expect(page.getByRole('button', { name: 'Save Module Changes' })).toBeDisabled();
  await editor.press('Control+a');
  await editor.evaluate(node => {
    const clipboard = new DataTransfer();
    clipboard.setData('text/plain', 'First observation');
    clipboard.setData('text/html', '<img src="/unapproved"><i>Unexpected clipboard HTML</i>');
    node.dispatchEvent(new ClipboardEvent('paste', { clipboardData: clipboard, bubbles: true, cancelable: true }));
  });
  await expect(editor).toHaveText('First observation');
  await expect(editor.locator('img,i')).toHaveCount(0);
  await editor.press('Control+a');
  await page.getByRole('button', { name: 'Bold', exact: true }).click();
  await page.getByRole('button', { name: 'Italic', exact: true }).click();
  await page.getByRole('button', { name: 'Numbered list' }).click();
  await page.getByRole('combobox', { name: 'Paragraph font' }).selectOption('font-mono');
  await expect(editor.locator('ol li')).toHaveText('First observation');
  await page.getByRole('button', { name: 'Save Module Changes' }).click();
  await expect(page.getByRole('status')).toContainText('Module changes saved.');
  expect(state.saved.startsWith('## Lesson goals\r\n\r\n')).toBeTruthy();
  expect(state.saved.endsWith(untouched)).toBeTruthy();
  expect(state.saves).toBe(1);
  await page.reload();
  await page.getByRole('button', { name: /Module 1: Sources/ }).click();
  await expect(editor.locator('ol li :is(b,strong)')).toHaveText('First observation');
  await expect(editor.locator('ol li :is(i,em)')).toHaveText('First observation');
  await expect(page.getByRole('combobox', { name: 'Paragraph font' })).toHaveValue('font-mono');
  await page.getByRole('button', { name: 'Publish course', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Unpublish to Edit' })).toBeVisible();
  expect(state.release).toBe(state.saved);
  await page.goto(`/courses/${courseId}?preview=1`);
  await page.getByRole('button', { name: new RegExp(lessonTitle) }).click();
  await expect(page.locator('.prose .font-mono ol li')).toHaveText('First observation');
  await expect(page.locator('.prose pre code')).toContainText('const second = 2;');
  await expect(page.getByRole('link', { name: 'Download: Original notes' })).toHaveAttribute('href', resource);
});

test('AI suggestions are manual, text-only, rejectable and invalidated when the draft changes', async ({ educatorPage: page }) => {
  const original = 'A **draft** explanation.';
  const reply = 'A clearer <b>literal example</b>.';
  const state = await draft(page, original);
  const requests: Array<{ message: string }> = [];
  await page.route('**/api/ai/tutor/chat', r => { requests.push(r.request().postDataJSON()); return r.fulfill({ json: { replyMarkdown: reply } }); });
  const editor = page.getByRole('textbox', { name: 'Paragraph block content' });
  const toggle = page.getByRole('button', { name: 'Refine paragraph' });
  const preview = page.getByRole('button', { name: 'Preview suggestion' });
  const accept = page.getByRole('button', { name: 'Accept suggestion' });
  await toggle.click();
  await page.getByLabel(/Editing instruction/).fill('Use concrete examples');
  expect(requests).toHaveLength(0);
  await preview.click();
  await expect(page.getByText(reply, { exact: true })).toBeVisible();
  expect(requests).toEqual([{ message: expect.stringContaining('Use concrete examples\nParagraph:\nA draft explanation.') }]);
  await expect(editor.locator('strong')).toHaveText('draft');
  await page.getByRole('button', { name: 'Reject suggestion' }).click();
  await expect(page.getByRole('button', { name: 'Save Module Changes' })).toBeDisabled();
  await toggle.click(); await preview.click();
  await expect(accept).toBeVisible();
  await editor.fill('A newer draft.');
  await expect(accept).toHaveCount(0);
  await preview.click(); await accept.click();
  await expect(editor).toHaveText(reply);
  await expect(editor.locator('b')).toHaveCount(0);
  expect(state.saved).toBe(original);
  await page.getByRole('button', { name: 'Save Module Changes' }).click();
  await expect(page.getByRole('status')).toContainText('Module changes saved.');
  expect(state.saved).toContain('&lt;b&gt;literal example&lt;/b&gt;');
});

test('release reader sanitizes stored content at display time and exposes no editor UI', async ({ learnerPage: page }) => {
  const contentMarkdown = [
    '## Read the evidence',
    '<div data-lesson-paragraph="font-serif"><p style="color:purple" onclick="unused()"><strong>Observed</strong> <em>result</em></p><ol><li>Check</li></ol><script type="application/json">{}</script><style>p{display:none}</style><iframe></iframe><a href="data:text/plain,unused">Untrusted link</a><img src="/api/unapproved" srcset="/unapproved"><span class="fixed inset-0" id="overlay">Label</span></div>',
    '[Untrusted local action](/api/settings) and [protocol relative](//example.test) and [unsafe scheme](javascript:void%280%29).',
    `[Download: Notes](${resource}) and [External source](https://example.test/notes).`,
    '<img src="https://example.test/raw-image">'
  ].join('\n\n');
  await page.route(`**/api/releases/course/${courseId}/mine`, r => r.fulfill({ json: {
    id: 'release', version: 1, courseId, title: 'Published evidence', progress: [], progressPercentage: 0, courseAssistantEnabled: false,
    modules: [{ id: 'module', moduleNumber: 1, title: 'Sources', lessons: [{ id: 'lesson', title: lessonTitle, readingTimeMinutes: 5, contentMarkdown }], quizzes: [] }]
  } }));
  await page.goto(`/app/courses/${courseId}/learn`);
  const body = page.locator('article.prose');
  await expect(body.getByRole('heading', { name: 'Read the evidence' })).toBeVisible();
  await expect(body.locator('.font-serif strong')).toHaveText('Observed');
  await expect(body.locator('.font-serif em')).toHaveText('result');
  await expect(body.locator('.font-serif ol li')).toHaveText('Check');
  await expect(body.locator('script, style, iframe, [onclick], [style], [src], [srcset], #overlay, .fixed')).toHaveCount(0);
  await expect(body.locator('[href]')).toHaveCount(2);
  await expect(body.getByRole('link', { name: 'Download: Notes' })).toHaveAttribute('href', resource);
  await expect(body.getByRole('link', { name: 'External source' })).toHaveAttribute('href', 'https://example.test/notes');
  await expect(page.getByRole('toolbar', { name: 'Paragraph formatting' })).toHaveCount(0);
});
