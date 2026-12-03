import { APP_ORIGIN, CANVAS_COURSE_ID as courseId, expect, test } from './fixtures';

test('the pinned release renders the saved video, timed track and transcript without changing lesson navigation', async ({ learnerPage: page }) => {
  const video = '/api/assets/55555555-5555-4555-8555-555555555555/download';
  const captionUrl = video.replace('/download', '/captions/66666666-6666-4666-8666-666666666666.vtt');
  await page.route(`**/api/releases/course/${courseId}/mine`, r => r.fulfill({ json: { id: 'release', courseId, title: 'Saved media workshop', version: 2,
    progressPercentage: 0, progress: [], courseAssistantEnabled: false, awardsCertificate: false, modules: [{ id: 'module', sourceModuleId: 'module', moduleNumber: 1,
      title: 'Studio', quizzes: [], lessons: [{ id: 'first', sourceLessonId: 'first', title: 'Released demonstration', videoUrl: video, captionUrl,
        transcriptText: '[00:01] Accessible speech', transcriptLanguage: 'en', contentMarkdown: 'Practice.', readingTimeMinutes: 1 },
        { id: 'second', sourceLessonId: 'second', title: 'Independent reading', contentMarkdown: 'Read.', readingTimeMinutes: 2 }] }] } }));
  await page.route(`**${video}`, r => r.fulfill({ contentType: 'video/mp4', body: Buffer.alloc(0) }));
  await page.route(`**${captionUrl}`, r => r.fulfill({ contentType: 'text/vtt', body: 'WEBVTT\n\n00:00:01.000 --> 00:00:03.000\nAccessible speech\n' }));
  await page.goto(`/app/courses/${courseId}/learn`);
  await expect(page.locator('video')).toHaveAttribute('aria-label', 'Released demonstration');
  await expect(page.locator('video source')).toHaveAttribute('src', video);
  await expect(page.locator('video track')).toHaveAttribute('src', captionUrl);
  await expect(page.getByText('Accessible speech', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Independent reading' }).click();
  await expect(page.locator('video, track')).toHaveCount(0);
  await expect(page.getByText('Interactive transcript')).toHaveCount(0);
});

test('a clean uploaded lesson video reveals optional media tools; generation and each replacement require consent', async ({ educatorPage: page }) => {
  const video = '55555555-5555-4555-8555-555555555555';
  const track = `/api/assets/${video}/captions/66666666-6666-4666-8666-666666666666.vtt`;
  const own = 'https://captions.example.test/own.vtt';
  let lesson = { id: 'intro', lessonNumber: 1, title: 'My demonstration', contentMarkdown: 'Watch and practice.', readingTimeMinutes: 5,
    videoUrl: '', captionUrl: own, transcriptText: 'My own words', transcriptLanguage: 'en' };
  let generates = 0;
  await page.route(`**/api/studio/courses/${courseId}/status`, r => r.fulfill({ json: { id: courseId, courseId, version: 1, mode: 'Manual', state: 'Reviewing', title: 'Media workshop' } }));
  await page.route(`**/api/courses/${courseId}`, r => r.fulfill({ json: { id: courseId, workspaceId: '00000000-0000-4000-8000-000000000001', title: 'Media workshop', isOwner: true,
    learningObjectives: [], modules: [{ id: 'm1', title: 'Studio', moduleNumber: 1, estimatedHours: 1, summary: '', lessons: [lesson], quizzes: [] }] } }));
  await page.route(`**/api/educator/courses/${courseId}/modules/m1`, r => {
    const change = r.request().postDataJSON().lessons[0];
    lesson = { ...lesson, ...change, contentMarkdown: change.content }; return r.fulfill({ json: {} });
  });
  await page.route('**/api/assets/uploads', r => { expect(r.request().postDataJSON()).toMatchObject({ contentType: 'video/mp4', purpose: 'CourseMaterial', courseId });
    return r.fulfill({ json: { uploadSessionId: 'u1', uploadUrl: `${APP_ORIGIN}/video-test-storage`, multipart: false } }); });
  await page.route('**/video-test-storage', r => r.fulfill({ status: 200, body: '' }));
  await page.route('**/api/assets/uploads/u1/complete', r => r.fulfill({ json: { id: video, status: 'Quarantined' } }));
  await page.route(`**/api/assets/${video}`, r => r.fulfill({ json: { status: 'Clean' } }));
  await page.route(`**/video/${video}/transcription`, r => {
    if (r.request().method() === 'POST') { generates++; return r.fulfill({ status: 202, json: { state: 'Queued' } }); }
    return r.fulfill({ json: generates ? { state: 'Ready', language: 'en', transcriptText: '[00:01] Reviewed speech',
      webVtt: 'WEBVTT\n\n00:00:01.000 --> 00:00:03.000\nReviewed speech\n', captionUrl: track } : { state: 'NotRequested' } });
  });

  await page.goto(`/studio/courses/${courseId}/edit`);
  await page.getByRole('button', { name: /Module 1: Studio/ }).click();
  await expect(page.getByRole('region', { name: 'Lesson video' })).toHaveCount(0);
  await expect(page.getByLabel('Your transcript', { exact: true })).toHaveCount(0);
  await page.getByLabel('Upload a lesson resource').setInputFiles({ name: 'lesson.mp4', mimeType: 'video/mp4', buffer: Buffer.from('ftyp test fixture') });
  await expect(page.getByLabel('Your transcript', { exact: true })).toHaveValue('My own words');
  await expect(page.getByRole('button', { name: 'Local transcription options' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Save Module Changes' }).click();
  await page.getByRole('button', { name: 'Local transcription options' }).click();
  await expect(page.getByRole('button', { name: 'Generate with offline Whisper' })).toBeVisible();
  expect(generates).toBe(0);
  await page.getByRole('button', { name: 'Generate with offline Whisper' }).click();
  await expect(page.getByLabel('Generated WebVTT preview')).toHaveValue(/00:00:01\.000 --> 00:00:03\.000/);
  await expect(page.getByLabel('Your transcript', { exact: true })).toHaveValue('My own words');
  await expect(page.getByLabel('Caption track (WebVTT)')).toHaveValue(own);
  page.once('dialog', dialog => dialog.dismiss());
  await page.getByRole('button', { name: 'Accept transcript' }).click();
  await expect(page.getByLabel('Your transcript', { exact: true })).toHaveValue('My own words');
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Accept timed captions' }).click();
  await expect(page.getByLabel('Caption track (WebVTT)')).toHaveValue(track);
  expect(lesson.captionUrl).toBe(own);
  await page.getByRole('button', { name: 'Save Module Changes' }).click();
  await expect(page.getByText('Module changes saved.', { exact: true })).toBeVisible();
  await expect(page.getByLabel('Caption track (WebVTT)')).toHaveValue(track);
  expect(lesson).toMatchObject({ title: 'My demonstration', videoUrl: `/api/assets/${video}/download`, captionUrl: track, transcriptText: 'My own words' });
  expect(generates).toBe(1);
});
