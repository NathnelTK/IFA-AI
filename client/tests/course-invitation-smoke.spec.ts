import { APP_ORIGIN, CANVAS_COURSE_ID as courseId, expect, test } from './fixtures';

const token = 't'.repeat(43);
const link = `/courses/join/invitation#${token}`;
const title = 'Unlisted preview for the invited account';
const expiresAt = '2026-01-22T12:00:00.000Z';

test('Studio distinguishes manual email from queued email and never promises delivery', async ({ educatorPage: page }) => {
  await page.route(`**/api/studio/courses/${courseId}/status`, route => route.fulfill({ json: { id: courseId, courseId, title, state: 'Published', version: 1 } }));
  await page.route(`**/api/courses/${courseId}`, route => route.fulfill({ json: { id: courseId, title, isOwner: true, isPublished: true, modules: [], visibility: 'Private', enrollmentMode: 'Open' } }));
  let requests = 0;
  await page.route(`**/api/courses/${courseId}/share`, route => {
    expect(route.request().postDataJSON()).toEqual({ recipientEmail: 'recipient@example.test' });
    const queued = requests++ > 0;
    return route.fulfill({ json: { shareUrl: queued ? null : link, shareCode: null, emailQueued: queued, expiresAt } });
  });
  await page.goto(`/studio/courses/${courseId}/edit`);
  const invite = page.getByRole('button', { name: 'Invite a learner' });
  await invite.click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('button', { name: 'Create invitation' }).click();
  expect(requests).toBe(0);
  await dialog.getByLabel('Recipient email').fill('recipient@example.test');
  await dialog.getByRole('button', { name: 'Create invitation' }).click();
  await expect(dialog.getByRole('status')).toContainText('No email was queued');
  await expect(dialog.getByLabel('Share link')).toHaveValue(`${APP_ORIGIN}${link}`);
  const mailto = new URL((await dialog.getByRole('link', { name: 'Open email client' }).getAttribute('href'))!);
  expect(decodeURIComponent(mailto.pathname)).toBe('recipient@example.test');
  expect(mailto.searchParams.get('body')).toContain(`${APP_ORIGIN}${link}`);
  await dialog.getByRole('button', { name: 'Close share dialog' }).click();
  await invite.click();
  await dialog.getByLabel('Recipient email').fill('recipient@example.test');
  await dialog.getByRole('button', { name: 'Create invitation' }).click();
  await expect(dialog.getByRole('status')).toContainText('Invitation email queued');
  await expect(dialog.getByRole('status')).toContainText('Delivery is not confirmed');
  await expect(dialog.getByLabel('Share link')).toHaveCount(0);
  expect(requests).toBe(2);
});

test('a signed-out recipient gets a sign-in prompt without leaking a token or preview', async ({ anonymousPage: page }) => {
  const previews: string[] = [];
  page.on('request', request => {
    const url = new URL(request.url());
    expect(url.pathname + url.search).not.toContain(token);
    if (url.pathname.includes('/invitations/')) previews.push(url.pathname);
  });
  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'Sign in to view this invitation' })).toBeVisible();
  const prompt = page.getByRole('heading', { name: 'Sign in to view this invitation' }).locator('..');
  await expect(prompt.getByRole('link', { name: 'Sign in', exact: true })).toHaveAttribute('href', '/login');
  await expect(prompt.getByRole('link', { name: 'Create an account' })).toHaveAttribute('href', '/register');
  await expect(page.getByText(title)).toHaveCount(0);
  expect(previews).toEqual([]);
});

test('the wrong account cannot see the course; the verified recipient previews and redeems by body', async ({ learnerPage: page }) => {
  let allowed = false;
  let redeemed = 0;
  page.on('request', request => {
    const url = new URL(request.url());
    expect(url.pathname + url.search).not.toContain(token);
  });
  await page.route('**/api/courses/invitations/preview', route => {
    expect(route.request().method()).toBe('POST');
    expect(route.request().postDataJSON()).toEqual({ token });
    return allowed ? route.fulfill({ json: { id: courseId, title, description: '', moduleCount: 2, estimatedDuration: '1 week', enrollmentMode: 'ApprovalRequired', expiresAt } })
      : route.fulfill({ status: 403, json: { message: 'Use the account with the invited, verified email address.' } });
  });
  await page.route('**/api/courses/invitations/redeem', route => {
    expect(route.request().postDataJSON()).toEqual({ token });
    redeemed++;
    return route.fulfill({ json: { courseId, success: true, status: 'PendingApproval', paymentRequired: false } });
  });
  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'Use the invited account' })).toBeVisible();
  await expect(page.getByText(title)).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Request Enrollment' })).toHaveCount(0);
  allowed = true;
  await page.getByRole('button', { name: 'Check access again' }).click();
  await expect(page.getByRole('heading', { name: title })).toBeVisible();
  await page.getByRole('button', { name: 'Request Enrollment' }).click();
  await expect(page.getByText(/Your educator must approve it/)).toBeVisible();
  expect(redeemed).toBe(1);
});
