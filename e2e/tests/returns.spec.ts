import { expect, Page, test } from '@playwright/test';

async function signInWithDevIdp(page: Page, email: string) {
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeVisible();
  await page.getByLabel('Account email').fill(email);
  await page.getByRole('button', { name: 'Sign in with Dev IdP' }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

function formatQty(value: number): string {
  return value.toFixed(3);
}

test.describe('T-20: Returns screen and settle dialog (/desk/returns)', () => {
  test('settles a consumable and returns a serialised asset with preview matching server result', async ({
    browser,
    page,
  }) => {
    const inchargeContext = await browser.newContext();
    const inchargePage = await inchargeContext.newPage();

    await signInWithDevIdp(inchargePage, 'seed.incharge@chitkara.edu.in');
    const setup = await inchargePage.evaluate(async () => {
      const me = await (await fetch('/api/me', { credentials: 'include' })).json();
      const labId = me.labs[0].id as string;
      const originalSettings = await (
        await fetch(`/api/labs/${labId}/settings`, { credentials: 'include' })
      ).json();
      const items = await (
        await fetch(`/api/labs/${labId}/items`, { credentials: 'include' })
      ).json();
      const solderItem = items.find((item: { sku: string }) => item.sku === 'IOT01-SOLDER-6040');
      const dsoItem = items.find((item: { sku: string }) => item.sku === 'IOT01-DSO-TBS1102');
      const assets = await (
        await fetch(`/api/labs/${labId}/items/${dsoItem.id}/assets`, { credentials: 'include' })
      ).json();
      const availableAsset = assets.find((asset: { status: string }) => asset.status === 'Available');
      const studentRes = await (
        await fetch('/api/students/lookup?roll=0000000001', { credentials: 'include' })
      ).json();
      return {
        labId,
        originalSettings,
        studentId: studentRes.id as string,
        solderId: solderItem.id as string,
        solderInitialTotal: Number(solderItem.totalQty),
        solderInitialAvailable: Number(solderItem.availableQty),
        dsoId: dsoItem.id as string,
        availableAssetId: availableAsset.id as string,
        availableAssetTag: availableAsset.assetTag as string,
      };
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

      // Create an issue containing 10 m of consumable solder and 1 serialised DSO
      const createdIssue = await page.evaluate(
        async ({ labId, studentId, solderId, dsoId, assetId }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          const res = await fetch(`/api/labs/${labId}/issues`, {
            method: 'POST',
            credentials: 'include',
            headers: {
              'Content-Type': 'application/json',
              'X-CSRF-TOKEN': csrf.requestToken,
              'Idempotency-Key': crypto.randomUUID(),
            },
            body: JSON.stringify({
              studentId,
              courseId: null,
              identificationMethod: 'IdCardScan',
              durationMinutes: 60,
              purpose: 'T-20 E2E return flow',
              lines: [
                { itemId: solderId, qty: 10, assetUnitId: null },
                { itemId: dsoId, qty: 1, assetUnitId: assetId },
              ],
            }),
          });
          if (!res.ok) {
            throw new Error(`Failed to create issue: ${res.status}`);
          }
          return (await res.json()) as { id: string; referenceNumber: number };
        },
        {
          labId: setup.labId,
          studentId: setup.studentId,
          solderId: setup.solderId,
          dsoId: setup.dsoId,
          assetId: setup.availableAssetId,
        },
      );
      const issueRef = `ISS-${String(createdIssue.referenceNumber).padStart(6, '0')}`;

      await page.getByRole('link', { name: 'Returns' }).click();
      await expect(page).toHaveURL(/\/desk\/returns$/);
      await expect(page.getByRole('heading', { name: 'Returns & Settlement' })).toBeVisible();

      // Scan student roll number to filter to Seed Student 1
      const scanInput = page.getByTestId('returns-scan-input');
      await expect(scanInput).toBeFocused();
      await scanInput.fill('0000000001');
      await scanInput.press('Enter');
      await expect(page.getByText('Filter: Seed Student 1 (0000000001)')).toBeVisible();

      const issueCard = page.locator('article', { hasText: issueRef });
      await expect(issueCard).toBeVisible();

      // 1. Settle consumable (10 m issued, 6 m returned -> 4 m consumed)
      const solderRow = issueCard.locator('tr', { hasText: 'IOT01-SOLDER-6040' });
      await solderRow.getByRole('button', { name: 'Settle' }).click();

      const settleDialog = page.getByRole('dialog', {
        name: 'Settle consumable Solder wire 0.8 mm',
      });
      await expect(settleDialog).toBeVisible();
      await expect(settleDialog).toContainText('10.000 m');
      await expect(settleDialog).toContainText('settlement closes this line immediately');

      await settleDialog.getByLabel('Quantity returned now').fill('6');
      const previewText = await settleDialog.getByTestId('settlement-preview').textContent();
      expect(previewText).toBe('6.000 m will go back on the shelf, 4.000 m will be recorded as consumed');

      const [settleHttpResponse] = await Promise.all([
        page.waitForResponse(
          (res) => res.url().includes('/api/issue-lines/') && res.url().endsWith('/return'),
        ),
        settleDialog.getByRole('button', { name: 'Confirm Settlement' }).click(),
      ]);
      expect(settleHttpResponse.status()).toBe(200);
      const settleServerResult = await settleHttpResponse.json();
      expect(Number(settleServerResult.quantityReturned)).toBe(6);
      expect(Number(settleServerResult.quantityConsumed)).toBe(4);
      expect(Number(settleServerResult.availableQty)).toBe(setup.solderInitialAvailable - 4);
      expect(Number(settleServerResult.totalQty)).toBe(setup.solderInitialTotal - 4);

      const statusBanner = page.getByRole('status');
      await expect(statusBanner).toBeVisible();
      await expect(statusBanner).toContainText('6.000 m returned to shelf');
      await expect(statusBanner).toContainText('4.000 m recorded as consumed');
      await expect(statusBanner).toContainText('Line Closed');
      await expect(statusBanner).toContainText(
        `${formatQty(setup.solderInitialAvailable - 4)} / ${formatQty(setup.solderInitialTotal - 4)} m`,
      );

      // 2. Scan serialised asset label to open serialised return dialog directly
      await scanInput.fill(`LS1:A:${setup.availableAssetTag}`);
      await scanInput.press('Enter');

      const serialDialog = page.getByRole('dialog', {
        name: `Return serialised asset ${setup.availableAssetTag}`,
      });
      await expect(serialDialog).toBeVisible();
      await expect(serialDialog.getByTestId('serialised-preview')).toContainText(
        `1.000 pcs will go back on the shelf; asset ${setup.availableAssetTag} will return to Available.`,
      );
      await expect(serialDialog.getByRole('button', { name: 'Report damage / lost' })).toBeDisabled();
      await expect(serialDialog).toContainText('Incident reporting arrives in a later update');

      const [serialHttpResponse] = await Promise.all([
        page.waitForResponse(
          (res) => res.url().includes('/api/issue-lines/') && res.url().endsWith('/return'),
        ),
        serialDialog.getByRole('button', { name: 'Returned intact' }).click(),
      ]);
      expect(serialHttpResponse.status()).toBe(200);
      const serialServerResult = await serialHttpResponse.json();
      expect(Number(serialServerResult.quantityReturned)).toBe(1);

      await expect(statusBanner).toContainText(`Asset ${setup.availableAssetTag}`);
      await expect(statusBanner).toContainText('1.000 pcs returned to shelf');
      await expect(statusBanner).toContainText('Issue Closed');

      // Verify asset unit status is back to Available on the server
      const finalAssetStatus = await inchargePage.evaluate(
        async ({ labId, dsoId, assetTag }) => {
          const assets = await (
            await fetch(`/api/labs/${labId}/items/${dsoId}/assets`, { credentials: 'include' })
          ).json();
          return assets.find((a: { assetTag: string }) => a.assetTag === assetTag)?.status;
        },
        { labId: setup.labId, dsoId: setup.dsoId, assetTag: setup.availableAssetTag },
      );
      expect(finalAssetStatus).toBe('Available');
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
});
