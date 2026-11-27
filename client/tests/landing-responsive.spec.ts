import { expect, test, type Page } from '@playwright/test';

test.use({ viewport: { width: 1440, height: 900 } });

test.beforeEach(async ({ page }) => {
	await page.emulateMedia({ reducedMotion: 'no-preference' });
	await page.route('**/api/auth/me', route => route.fulfill({ status: 401, json: {} }));
});

async function expectVerticalReadingOrder(page: Page) {
	const cards = page.locator('#audiences article');
	await expect(cards).toHaveCount(3);
	await expect.poll(() => cards.evaluateAll(elements => {
		let previousBottom = -Infinity;
		return elements.every(element => {
			const rect = element.getBoundingClientRect();
			const stacked = rect.top >= previousBottom - 1 && rect.left >= -1 && rect.right <= document.documentElement.clientWidth + 1;
			previousBottom = rect.bottom;
			return stacked;
		});
	})).toBe(true);

	for (const card of await cards.all()) {
		// Read from the eyebrow to the last bullet without moving the page horizontally.
		for (const text of [card.locator('.wf-kicker'), card.locator('li').last()]) {
			await text.evaluate(el => window.scrollBy({ top: el.getBoundingClientRect().top - 32, behavior: 'instant' }));
			await expect(text).toBeInViewport({ ratio: 1 });
		}
	}
}

test('audience cards follow vertical scroll forward and back, then release the next section', async ({ page }) => {
	await page.goto('/');
	await page.evaluate(() => document.fonts.ready);
	const section = page.locator('#audiences');
	const cards = section.locator('article');
	await expect.poll(() => cards.nth(1).evaluate(el => el.getBoundingClientRect().left)).toBeGreaterThan(1);

	for (const position of [0, 0.5, 1, 2, 1, 0, 2]) {
		await section.evaluate((el, position) => {
			window.scrollBy({ top: el.getBoundingClientRect().top + position * el.clientWidth, behavior: 'instant' });
		}, position);
		const index = Math.floor(position);
		const card = cards.nth(index);
		await expect.poll(() => card.evaluate((el, fraction) => {
			const rect = el.getBoundingClientRect();
			return Math.max(Math.abs(rect.top), Math.abs(rect.left + fraction * rect.width));
		}, position - index)).toBeLessThanOrEqual(1);
		if (Number.isInteger(position)) await expect(card.locator('.audience-copy')).toBeInViewport({ ratio: 1 });
	}
	await page.evaluate(() => window.scrollBy({ top: window.innerHeight, behavior: 'instant' }));
	await expect.poll(() => page.locator('#trust').evaluate(el => Math.abs(el.getBoundingClientRect().top))).toBeLessThanOrEqual(1);
});

test('phone, tablet and short desktop cards remain in normal scroll flow after resize', async ({ page }) => {
	await page.goto('/');
	for (const viewport of [{ width: 1050, height: 800 }, { width: 390, height: 844 }, { width: 1280, height: 500 }]) {
		await page.setViewportSize(viewport);
		await expectVerticalReadingOrder(page);
	}
});

test('system and saved reduced-motion preferences expose every desktop card', async ({ page }) => {
	await page.emulateMedia({ reducedMotion: 'reduce' });
	await page.goto('/');
	await expectVerticalReadingOrder(page);

	await page.emulateMedia({ reducedMotion: 'no-preference' });
	await expect(page.locator('html')).toHaveAttribute('data-reduced-motion', 'false');
	await page.evaluate(() => localStorage.setItem('witforge-preferences:device', JSON.stringify({ reducedMotion: true })));
	await page.reload();
	await expect(page.locator('html')).toHaveAttribute('data-reduced-motion', 'true');
	await expectVerticalReadingOrder(page);
});
