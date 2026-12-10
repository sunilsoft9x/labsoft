import { expect, Page, test } from '@playwright/test';

const STAFF_NAV_PATHS = [
  '/desk',
  '/desk/returns',
  '/approvals',
  '/items',
  '/storage',
  '/purchase-orders',
  '/stocktake',
  '/reports',
  '/settings/lab',
  '/department',
  '/admin',
];

async function signInWithDevIdp(page: Page, email: string) {
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeVisible();
  await page.getByLabel('Account email').fill(email);
  await page.getByRole('button', { name: 'Sign in with Dev IdP' }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

async function signOut(page: Page) {
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeVisible();
}

test.describe('T-21: Items, storage, and student portal', () => {
  test('staff manages items, inspects ledger & serialised assets, and respects cost/edit permissions', async ({
    page,
  }) => {
    await signInWithDevIdp(page, 'seed.incharge@chitkara.edu.in');

    await page.getByRole('link', { name: 'Items' }).click();
    await expect(page).toHaveURL(/\/items$/);
    await expect(page.getByRole('heading', { name: 'Items Catalogue' })).toBeVisible();

    await expect(page.getByText('IOT01-DSO-TBS1102')).toBeVisible();
    await expect(page.getByText('IOT01-SOLDER-6040')).toBeVisible();
    await expect(page.getByRole('columnheader', { name: 'Avg Cost (INR)' })).toBeVisible();

    // Search and location filtering
    await page.getByLabel('Search SKU or Name').fill('SOLDER');
    await expect(page.getByText('IOT01-SOLDER-6040')).toBeVisible();
    await expect(page.getByText('IOT01-DSO-TBS1102')).toHaveCount(0);
    await page.getByLabel('Search SKU or Name').fill('');
    await expect(page.getByText('IOT01-DSO-TBS1102')).toBeVisible();

    // Open ledger drawer on bulk consumable item
    const solderRow = page.locator('tr', { hasText: 'IOT01-SOLDER-6040' });
    await solderRow.getByRole('button', { name: 'View ledger' }).click();
    const solderDialog = page.getByRole('dialog', { name: /Item ledger for Solder wire/i });
    await expect(solderDialog).toBeVisible();
    await expect(solderDialog.getByText('OpeningBalance')).toBeVisible();
    await expect(solderDialog.getByText('+500.000').first()).toBeVisible();
    await expect(solderDialog.getByText(/IST/).first()).toBeVisible();
    await solderDialog.getByRole('button', { name: 'Close' }).click();

    // Open ledger drawer & serialised assets tab on DSO
    const dsoRow = page.locator('tr', { hasText: 'IOT01-DSO-TBS1102' });
    await dsoRow.getByRole('button', { name: 'View ledger' }).click();
    const dsoDialog = page.getByRole('dialog', { name: /Item ledger for Tektronix/i });
    await dsoDialog.getByRole('button', { name: /Serialised Assets/ }).click();
    await expect(dsoDialog.getByText('DSO-TEK-0001', { exact: true })).toBeVisible();
    await expect(dsoDialog.getByText('LS1:A:DSO-TEK-0001', { exact: true })).toBeVisible();
    await dsoDialog.getByRole('button', { name: 'Close' }).click();

    // Create and edit an item, confirming persistence after reload
    const suffix = Date.now().toString().slice(-6);
    const sku = `IOT01-E2E-${suffix}`;
    await page.getByRole('button', { name: 'Add item' }).click();
    const createDialog = page.getByRole('dialog', { name: 'Create item' });
    await createDialog.getByLabel('SKU').fill(sku);
    await createDialog.getByLabel('Category').fill('Sensors');
    await createDialog.getByLabel('Item Name').fill(`E2E Sensor ${suffix}`);
    await createDialog.getByLabel('Min Threshold').fill('2.5');
    await createDialog.getByRole('button', { name: 'Create item' }).click();

    const createdRow = page.locator('tr', { hasText: sku });
    await expect(createdRow).toBeVisible();
    await expect(createdRow.getByText(`E2E Sensor ${suffix}`)).toBeVisible();

    await createdRow.getByRole('button', { name: 'Edit' }).click();
    const editDialog = page.getByRole('dialog', { name: `Edit E2E Sensor ${suffix}` });
    await editDialog.getByLabel('Item Name').fill(`E2E Sensor Updated ${suffix}`);
    await editDialog.getByRole('button', { name: 'Save changes' }).click();
    await expect(page.getByText(`E2E Sensor Updated ${suffix}`)).toBeVisible();

    await page.reload();
    await expect(page.getByText(`E2E Sensor Updated ${suffix}`)).toBeVisible();

    await signOut(page);

    // Instructor lacks cost.view and items.edit
    await signInWithDevIdp(page, 'seed.instructor@chitkara.edu.in');
    await page.getByRole('link', { name: 'Items' }).click();
    await expect(page.getByText('IOT01-DSO-TBS1102')).toBeVisible();
    await expect(page.getByRole('columnheader', { name: 'Avg Cost (INR)' })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Add item' })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Edit' })).toHaveCount(0);
  });

  test('staff browses storage tree, inspects location items, and adds Almirah/Shelf/Box', async ({
    page,
  }) => {
    await signInWithDevIdp(page, 'seed.incharge@chitkara.edu.in');
    await page.getByRole('link', { name: 'Storage' }).click();
    await expect(page).toHaveURL(/\/storage$/);
    await expect(page.getByRole('heading', { name: 'Storage Hierarchy' })).toBeVisible();

    const tree = page.getByRole('list', { name: 'Storage location tree' });
    await expect(tree.getByText('ALM01')).toBeVisible();
    await expect(tree.getByText('SHF01')).toBeVisible();
    await expect(tree.getByText('BOX01')).toBeVisible();

    await tree.getByRole('button', { name: /BOX01/ }).click();
    await expect(page.getByRole('heading', { name: 'Items in BOX01' })).toBeVisible();
    await expect(page.getByText('IOT01-SOLDER-6040')).toBeVisible();

    const suffix = Date.now().toString().slice(-6);
    const almCode = `E2E-ALM-${suffix}`;
    const shfCode = `E2E-SHF-${suffix}`;
    const boxCode = `E2E-BOX-${suffix}`;

    await page.getByLabel('New almirah code').fill(almCode);
    await page.getByRole('button', { name: 'Create Almirah' }).click();
    await expect(tree.getByText(almCode)).toBeVisible();

    await page.getByLabel('New Shelf code').fill(shfCode);
    await page.getByRole('button', { name: 'Add Shelf' }).click();
    await expect(tree.getByText(shfCode)).toBeVisible();

    await page.getByLabel('New Box code').fill(boxCode);
    await page.getByRole('button', { name: 'Add Box' }).click();
    await expect(tree.getByText(boxCode)).toBeVisible();

    await page.reload();
    await expect(tree.getByText(almCode)).toBeVisible();
    await expect(tree.getByText(shfCode)).toBeVisible();
    await expect(tree.getByText(boxCode)).toBeVisible();
  });

  test('student sees read-only portal with IST countdowns, no staff nav, and 403 on staff APIs', async ({
    page,
  }) => {
    // Capture real labId and itemId from an Incharge session first so we can verify real 403s below.
    await signInWithDevIdp(page, 'seed.incharge@chitkara.edu.in');
    const labAndItem = await page.evaluate(async () => {
      const me = await (await fetch('/api/me', { credentials: 'include' })).json();
      const labId = me.labs[0].id as string;
      const items = await (await fetch(`/api/labs/${labId}/items`, { credentials: 'include' })).json();
      return { labId, itemId: items[0].id as string };
    });
    await signOut(page);

    // Stub only GET /api/students/me/issues so dev DB conservation remains untouched.
    const dueIso = new Date(Date.now() + 90 * 60 * 1000).toISOString();
    await page.route('**/api/students/me/issues*', async (route) => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([
          {
            id: '00000000-0000-0000-0000-000000000101',
            referenceNumber: 42,
            labId: labAndItem.labId,
            labName: 'IoT Lab',
            issueType: 'Hourly',
            status: 'Issued',
            purpose: 'Sensor experiment',
            requestedAt: null,
            approvedAt: null,
            issuedAt: new Date(Date.now() - 30 * 60 * 1000).toISOString(),
            dueAt: dueIso,
            closedAt: null,
            lines: [
              {
                id: '00000000-0000-0000-0000-000000000201',
                itemId: labAndItem.itemId,
                itemSku: 'IOT01-DSO-TBS1102',
                itemName: 'Tektronix 100 MHz DSO',
                unitCode: 'pcs',
                kind: 'Returnable',
                tracking: 'Serialised',
                assetUnitId: '00000000-0000-0000-0000-000000000301',
                assetTag: 'DSO-TEK-0001',
                quantityIssued: 1,
                quantityReturned: 0,
                quantityConsumed: 0,
                quantityIncident: 0,
                lineStatus: 'Open',
              },
            ],
          },
          {
            id: '00000000-0000-0000-0000-000000000102',
            referenceNumber: 12,
            labId: labAndItem.labId,
            labName: 'IoT Lab',
            issueType: 'Hourly',
            status: 'Closed',
            purpose: null,
            requestedAt: null,
            approvedAt: null,
            issuedAt: '2026-12-08T04:00:00Z',
            dueAt: '2026-12-08T06:00:00Z',
            closedAt: '2026-12-08T05:30:00Z',
            lines: [
              {
                id: '00000000-0000-0000-0000-000000000202',
                itemId: labAndItem.itemId,
                itemSku: 'IOT01-SOLDER-6040',
                itemName: 'Solder wire 0.8 mm',
                unitCode: 'm',
                kind: 'Consumable',
                tracking: 'Bulk',
                assetUnitId: null,
                assetTag: null,
                quantityIssued: 10,
                quantityReturned: 6,
                quantityConsumed: 4,
                quantityIncident: 0,
                lineStatus: 'Closed',
              },
            ],
          },
        ]),
      });
    });

    await signInWithDevIdp(page, 'seed.student1@chitkara.edu.in');
    await expect(page).toHaveURL(/\/student$/);
    await expect(page.getByRole('heading', { name: 'Student Portal' })).toBeVisible();

    // Student sees no staff navigation and no active lab selector.
    const nav = page.getByRole('navigation', { name: 'Main navigation' });
    await expect(nav.getByRole('link', { name: 'My Loans' })).toBeVisible();
    await expect(nav.locator('a')).toHaveCount(1);
    for (const staffPath of STAFF_NAV_PATHS) {
      await expect(nav.locator(`a[href="${staffPath}"]`)).toHaveCount(0);
    }
    await expect(page.getByLabel('Active lab')).toHaveCount(0);

    // Direct navigation to staff routes redirects to /forbidden.
    await page.goto('/items');
    await expect(page).toHaveURL(/\/forbidden$/);
    await expect(page.getByRole('heading', { name: 'Access denied' })).toBeVisible();

    await page.goto('/storage');
    await expect(page).toHaveURL(/\/forbidden$/);

    // Return to /student and verify IST countdowns, history, and real profile PATCH.
    await page.getByRole('link', { name: 'Go to your home page' }).click();
    await expect(page).toHaveURL(/\/student$/);
    await expect(page.getByText('ISS-000042')).toBeVisible();
    await expect(page.getByText(/Due in 1h \d+m/)).toBeVisible();
    await expect(page.getByText(/Due: .*IST/)).toBeVisible();
    await expect(page.getByText('ISS-000012')).toBeVisible();
    await expect(page.getByText(/Consumed 4\.000/)).toBeVisible();

    const phoneInput = page.getByLabel('Phone (E.164 format)');
    await phoneInput.fill('invalid-phone');
    await page.getByRole('button', { name: 'Save contact preferences' }).click();
    await expect(
      page.getByText('Phone number must use E.164 format, e.g. +919876543210.'),
    ).toBeVisible();

    await phoneInput.fill('+919876543210');
    const predueCheckbox = page.getByLabel('Pre-due reminder emails');
    const wasChecked = await predueCheckbox.isChecked();
    await predueCheckbox.setChecked(!wasChecked);
    await page.getByRole('button', { name: 'Save contact preferences' }).click();
    await expect(
      page.getByText('Contact details and notification preferences saved.'),
    ).toBeVisible();

    await page.reload();
    await expect(page.getByLabel('Phone (E.164 format)')).toHaveValue('+919876543210');
    await expect(page.getByLabel('Pre-due reminder emails')).toBeChecked({ checked: !wasChecked });

    // Restore original predue preference.
    await page.getByLabel('Pre-due reminder emails').setChecked(wasChecked);
    await page.getByRole('button', { name: 'Save contact preferences' }).click();
    await expect(
      page.getByText('Contact details and notification preferences saved.'),
    ).toBeVisible();

    // Every staff API must return 403 for the authenticated student session.
    const statuses = await page.evaluate(async ({ labId, itemId }) => {
      const csrfRes = await fetch('/api/antiforgery', { credentials: 'include' });
      const { requestToken } = (await csrfRes.json()) as { requestToken: string };

      const getEndpoints = [
        '/api/units',
        '/api/departments',
        '/api/students/lookup?roll=0000000001',
        `/api/labs/${labId}/items`,
        `/api/labs/${labId}/items/${itemId}/ledger`,
        `/api/labs/${labId}/items/${itemId}/assets`,
        `/api/labs/${labId}/locations`,
      ];

      const results: Array<{ endpoint: string; status: number }> = [];
      for (const endpoint of getEndpoints) {
        const res = await fetch(endpoint, { credentials: 'include' });
        results.push({ endpoint: `GET ${endpoint}`, status: res.status });
      }

      const postItemRes = await fetch(`/api/labs/${labId}/items`, {
        method: 'POST',
        credentials: 'include',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': requestToken,
          'Idempotency-Key': crypto.randomUUID(),
        },
        body: JSON.stringify({
          sku: 'STU-FORBIDDEN',
          name: 'Forbidden',
          category: 'Test',
          kind: 'Consumable',
          tracking: 'Bulk',
          unitCode: 'pcs',
          minThreshold: 0,
        }),
      });
      results.push({ endpoint: `POST /api/labs/${labId}/items`, status: postItemRes.status });

      const postLocRes = await fetch(`/api/labs/${labId}/locations`, {
        method: 'POST',
        credentials: 'include',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': requestToken,
          'Idempotency-Key': crypto.randomUUID(),
        },
        body: JSON.stringify({ level: 'Almirah', code: 'STU-FORBIDDEN-ALM' }),
      });
      results.push({ endpoint: `POST /api/labs/${labId}/locations`, status: postLocRes.status });

      return results;
    }, labAndItem);

    for (const entry of statuses) {
      expect(entry.status, `${entry.endpoint} should return 403`).toBe(403);
    }
  });
});
