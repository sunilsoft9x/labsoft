import { expect, Page, test } from '@playwright/test';

async function signInWithDevIdp(page: Page, email: string) {
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeVisible();
  await page.getByLabel('Account email').fill(email);
  await page.getByRole('button', { name: 'Sign in with Dev IdP' }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

test.describe('T-19: Counter desk (/desk)', () => {
  test('attendant completes a two-item checkout with keyboard only', async ({ browser, page }) => {
    const inchargeContext = await browser.newContext();
    const inchargePage = await inchargeContext.newPage();

    await signInWithDevIdp(inchargePage, 'seed.incharge@chitkara.edu.in');
    const setup = await inchargePage.evaluate(async () => {
      const me = await (await fetch('/api/me', { credentials: 'include' })).json();
      const labId = me.labs[0].id as string;
      const originalSettings = await (
        await fetch(`/api/labs/${labId}/settings`, { credentials: 'include' })
      ).json();
      const items = await (await fetch(`/api/labs/${labId}/items`, { credentials: 'include' })).json();
      const dsoItem = items.find((item: { sku: string }) => item.sku === 'IOT01-DSO-TBS1102');
      const assets = await (
        await fetch(`/api/labs/${labId}/items/${dsoItem.id}/assets`, { credentials: 'include' })
      ).json();
      const availableAsset = assets.find((asset: { status: string }) => asset.status === 'Available');
      return { labId, originalSettings, availableAssetTag: availableAsset.assetTag as string };
    });

    const updateSettings = async (settingsBody: Record<string, unknown>) => {
      await inchargePage.evaluate(
        async ({ labId, body }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          const res = await fetch(`/api/labs/${labId}/settings`, {
            method: 'PUT',
            credentials: 'include',
            headers: {
              'Content-Type': 'application/json',
              'X-CSRF-TOKEN': csrf.requestToken,
              'Idempotency-Key': crypto.randomUUID(),
            },
            body: JSON.stringify(body),
          });
          if (!res.ok) {
            throw new Error(`Failed to update lab settings: ${res.status}`);
          }
        },
        { labId: setup.labId, body: settingsBody },
      );
    };

    try {
      await updateSettings({
        hourlyDefaultMin: setup.originalSettings.hourlyDefaultMin,
        hourlyMaxExtensionMin: setup.originalSettings.hourlyMaxExtensionMin,
        daysDefault: setup.originalSettings.daysDefault,
        daysMax: setup.originalSettings.daysMax,
        openTime: '00:00:00',
        closeTime: '23:59:59',
        workingDays: [1, 2, 3, 4, 5, 6, 7],
      });

      await signInWithDevIdp(page, 'seed.attendant@chitkara.edu.in');
      await expect(page).toHaveURL(/\/desk$/);
      await expect(page.getByRole('heading', { name: 'Counter Desk' })).toBeVisible();

      const scanInput = page.getByTestId('scan-input');
      await expect(scanInput).toBeFocused();

      // 1. Scan student roll number (keyboard only)
      await page.keyboard.type('0000000001');
      await page.keyboard.press('Enter');
      await expect(page.getByText('Seed Student 1', { exact: true })).toBeVisible();

      // 2. Scan first item (bulk) and update quantity to 2 with F2 + Enter
      await page.keyboard.type('LS1:I:IOT01-ESP32-WROOM');
      await page.keyboard.press('Enter');
      await expect(page.getByText('ESP32 dev board', { exact: true })).toBeVisible();

      await page.keyboard.press('F2');
      await expect(page.getByLabel('Quantity for ESP32 dev board')).toBeFocused();
      await page.keyboard.type('2');
      await page.keyboard.press('Enter');
      await expect(page.getByLabel('Quantity for ESP32 dev board')).toHaveValue('2');
      await expect(scanInput).toBeFocused();

      // 3. Scan second item (serialised asset)
      await page.keyboard.type(`LS1:A:${setup.availableAssetTag}`);
      await page.keyboard.press('Enter');
      await expect(page.getByText('Tektronix 100 MHz DSO', { exact: true })).toBeVisible();
      await expect(
        page.locator('tr', { hasText: `Asset ${setup.availableAssetTag}` }),
      ).toBeVisible();

      // 4. Confirm checkout with F9
      await page.keyboard.press('F9');
      const receiptBanner = page.getByRole('status');
      await expect(receiptBanner).toBeVisible();
      await expect(receiptBanner).toContainText(/ISS-\d{6}/);
      await expect(page.getByText('Seed Student 1', { exact: true })).toHaveCount(0);
      await expect(scanInput).toBeFocused();
    } finally {
      try {
        await updateSettings({
          hourlyDefaultMin: setup.originalSettings.hourlyDefaultMin,
          hourlyMaxExtensionMin: setup.originalSettings.hourlyMaxExtensionMin,
          daysDefault: setup.originalSettings.daysDefault,
          daysMax: setup.originalSettings.daysMax,
          openTime: setup.originalSettings.openTime,
          closeTime: setup.originalSettings.closeTime,
          workingDays: setup.originalSettings.workingDays,
        });
      } finally {
        await inchargeContext.close();
      }
    }
  });

  test('student with a hold cannot be issued to and errors keep basket intact', async ({ page }) => {
    await signInWithDevIdp(page, 'seed.attendant@chitkara.edu.in');
    await expect(page).toHaveURL(/\/desk$/);

    let issuePostAttempts = 0;
    await page.route('**/api/labs/*/issues', async (route) => {
      issuePostAttempts += 1;
      await route.continue();
    });

    await page.route('**/api/students/lookup?roll=0000000002', async (route) => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: '00000000-0000-0000-0000-000000000002',
          rollNo: '0000000002',
          fullName: 'Seed Student 2',
          email: 'seed.student2@chitkara.edu.in',
          program: 'Engineering',
          batch: '2026',
          semester: 1,
          activeHolds: [{ labId: null, reason: 0, placedAt: '2026-12-09T10:00:00Z' }],
          openIssues: [],
        }),
      });
    });

    const scanInput = page.getByTestId('scan-input');
    await scanInput.fill('0000000002');
    await scanInput.press('Enter');
    await expect(page.getByRole('alert', { name: 'Student hold blocker' })).toBeVisible();
    await expect(page.getByText('Overdue')).toBeVisible();

    await scanInput.fill('LS1:I:IOT01-RES-10K');
    await scanInput.press('Enter');
    await expect(page.getByText('Resistor 10k 1/4 W', { exact: true })).toBeVisible();

    const confirmBtn = page.getByRole('button', { name: 'Confirm Issue (F9)' });
    await expect(confirmBtn).toBeDisabled();

    await page.keyboard.press('F9');
    expect(issuePostAttempts).toBe(0);
    await expect(page.getByText('Resistor 10k 1/4 W', { exact: true })).toBeVisible();
  });
});
