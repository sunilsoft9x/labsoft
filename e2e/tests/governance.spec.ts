import { Browser, BrowserContext, expect, Page, test } from '@playwright/test';

type StorageState = Awaited<ReturnType<BrowserContext['storageState']>>;

async function signInWithDevIdp(page: Page, email: string) {
  await page.goto('/login');
  await expect(page.getByRole('heading', { name: 'Sign in to LabSoft' })).toBeVisible();
  for (let attempt = 0; attempt < 2; attempt++) {
    await page.getByLabel('Account email').fill(email);
    await page.getByRole('button', { name: 'Sign in with Dev IdP' }).click();
    const signOutBtn = page.getByRole('button', { name: 'Sign out' });
    const rateLimited = page.getByRole('alert').filter({ hasText: 'Too Many Requests' });
    const winner = await Promise.race([
      signOutBtn.waitFor({ state: 'visible', timeout: 8_000 }).then(() => 'ok' as const),
      rateLimited.waitFor({ state: 'visible', timeout: 8_000 }).then(() => 'rate_limited' as const),
    ]).catch(() => 'timeout' as const);
    if (winner === 'ok') {
      return;
    }
    if (winner === 'rate_limited' && attempt === 0) {
      await page.waitForTimeout(61_000);
      continue;
    }
    break;
  }
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

async function captureStorageStates(browser: Browser, emails: string[]) {
  const states: Record<string, StorageState> = {};
  for (const email of emails) {
    const context = await browser.newContext();
    const page = await context.newPage();
    await signInWithDevIdp(page, email);
    states[email] = await context.storageState();
    await context.close();
  }
  return states;
}

async function getPrimaryLabContext(page: Page) {
  return page.evaluate(async () => {
    const me = await (await fetch('/api/me', { credentials: 'include' })).json();
    const lab = me.labs[0] as { id: string; name: string; departmentId: string };
    const items = await (await fetch(`/api/labs/${lab.id}/items`, { credentials: 'include' })).json();
    const student = await (
      await fetch('/api/students/lookup?roll=0000000001', { credentials: 'include' })
    ).json();
    return {
      labId: lab.id,
      labName: lab.name,
      departmentId: lab.departmentId,
      studentId: student.id as string,
      esp32ItemId: items.find((i: { sku: string }) => i.sku === 'IOT01-ESP32-WROOM').id as string,
    };
  });
}

test.describe('T-31: Governance screens', () => {
  let states: Record<string, StorageState>;

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(150_000);
    states = await captureStorageStates(browser, [
      'admin@chitkara.edu.in',
      'seed.department-head@chitkara.edu.in',
      'seed.incharge@chitkara.edu.in',
      'seed.instructor@chitkara.edu.in',
      'seed.attendant@chitkara.edu.in',
    ]);
  });

  test('/approvals: Incharge approves a Days loan request created by Instructor', async ({
    browser,
  }) => {
    const instructorContext = await browser.newContext({
      storageState: states['seed.instructor@chitkara.edu.in'],
    });
    const inchargeContext = await browser.newContext({
      storageState: states['seed.incharge@chitkara.edu.in'],
    });

    try {
      const instructorPage = await instructorContext.newPage();
      await instructorPage.goto('/items');
      const ctx = await getPrimaryLabContext(instructorPage);

      const createdReq = await instructorPage.evaluate(
        async ({ labId, studentId, itemId }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          const res = await fetch(`/api/labs/${labId}/issue-requests`, {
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
              identificationMethod: 'RollNoTyped',
              durationDays: 3,
              purpose: 'E2E Approvals Queue Test',
              projectGuideEmail: 'guide@chitkara.edu.in',
              lines: [{ itemId, qty: 1 }],
            }),
          });
          if (!res.ok) throw new Error(`Failed to create Days request: ${res.status}`);
          return (await res.json()) as { id: string; referenceNumber: number };
        },
        { labId: ctx.labId, studentId: ctx.studentId, itemId: ctx.esp32ItemId },
      );

      const page = await inchargeContext.newPage();
      await page.goto('/approvals');
      await expect(page.getByRole('heading', { name: 'Approvals Queue' })).toBeVisible();

      const card = page.getByTestId(`days-request-${createdReq.id}`);
      await expect(card).toBeVisible();
      await card.getByRole('button', { name: 'Approve' }).click();

      await expect(page.getByText('Days loan request approved.')).toBeVisible();
      await expect(card).toHaveCount(0);
    } finally {
      await instructorContext.close();
      await inchargeContext.close();
    }
  });

  test('/purchase-orders: Instructor creates and submits PO, Incharge approves, Instructor receives goods', async ({
    browser,
  }) => {
    const suffix = Date.now().toString().slice(-6);
    const poNumber = `PO-E2E-${suffix}`;
    const instructorContext = await browser.newContext({
      storageState: states['seed.instructor@chitkara.edu.in'],
    });
    const inchargeContext = await browser.newContext({
      storageState: states['seed.incharge@chitkara.edu.in'],
    });

    try {
      const page = await instructorContext.newPage();
      await page.goto('/purchase-orders');
      await expect(page.getByRole('heading', { name: 'Purchase Orders' })).toBeVisible();

      const newBtn = page.getByRole('button', { name: 'New Purchase Order' });
      await expect(newBtn).toBeEnabled();
      await newBtn.click();

      const dialog = page.getByRole('dialog', { name: 'New Purchase Order' });
      await dialog.locator('input').nth(0).fill(poNumber);
      await dialog.locator('input').nth(1).fill('E2E Instruments Pvt Ltd');
      await dialog.getByRole('button', { name: 'Save draft' }).click();

      const card = page.getByTestId(`po-card-${poNumber}`);
      await expect(card).toBeVisible();
      await card.getByRole('button', { name: 'Submit for approval' }).click();
      await expect(page.getByText('Purchase order submitted for approval.')).toBeVisible();

      // Incharge approves
      const inchargePage = await inchargeContext.newPage();
      await inchargePage.goto('/purchase-orders');
      const inchargeCard = inchargePage.getByTestId(`po-card-${poNumber}`);
      await expect(inchargeCard).toBeVisible();
      await inchargeCard.getByRole('button', { name: 'Approve' }).click();
      await expect(inchargePage.getByText('Purchase order approved.')).toBeVisible();

      // Instructor receives goods
      await page.reload();
      await expect(card.getByRole('button', { name: 'Receive goods' })).toBeVisible();
      await card.getByRole('button', { name: 'Receive goods' }).click();

      const receiptDialog = page.getByRole('dialog', { name: `Receive goods for ${poNumber}` });
      await expect(receiptDialog).toBeVisible();
      await receiptDialog.getByRole('button', { name: 'Confirm receipt' }).click();

      await expect(page.getByText('Goods receipt recorded (Received).')).toBeVisible();
    } finally {
      await instructorContext.close();
      await inchargeContext.close();
    }
  });

  test('/stocktake: Attendant records shelf count draft and Incharge applies adjustment', async ({
    browser,
  }) => {
    const suffix = Date.now().toString().slice(-6);
    const sku = `IOT01-ST-${suffix}`;
    const attendantContext = await browser.newContext({
      storageState: states['seed.attendant@chitkara.edu.in'],
    });
    const inchargeContext = await browser.newContext({
      storageState: states['seed.incharge@chitkara.edu.in'],
    });

    try {
      const inchargePage = await inchargeContext.newPage();
      await inchargePage.goto('/items');
      const ctx = await getPrimaryLabContext(inchargePage);

      await inchargePage.evaluate(
        async ({ labId, sku }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          const res = await fetch(`/api/labs/${labId}/items`, {
            method: 'POST',
            credentials: 'include',
            headers: {
              'Content-Type': 'application/json',
              'X-CSRF-TOKEN': csrf.requestToken,
              'Idempotency-Key': crypto.randomUUID(),
            },
            body: JSON.stringify({
              sku,
              name: `Stocktake Probe ${sku}`,
              description: 'E2E stocktake item',
              category: 'Test',
              kind: 'Returnable',
              tracking: 'Bulk',
              unitCode: 'pcs',
              locationId: null,
              minThreshold: 0,
              batchNo: null,
              expiryDate: null,
            }),
          });
          if (!res.ok) throw new Error(`Failed to create item: ${res.status}`);
        },
        { labId: ctx.labId, sku },
      );

      const page = await attendantContext.newPage();
      await page.goto('/stocktake');
      await expect(page.getByRole('heading', { name: 'Stocktake (Shelf Audit)' })).toBeVisible();

      const qtyInput = page.getByLabel(`Counted qty for ${sku}`);
      await expect(qtyInput).toBeVisible();
      await qtyInput.fill('5');
      await page.getByLabel('Count notes').fill(`E2E audit ${suffix}`);
      await page.getByRole('button', { name: 'Save Stocktake Draft' }).click();
      await expect(page.getByText('Stocktake draft saved for Incharge review.')).toBeVisible();

      await inchargePage.goto('/stocktake');
      await inchargePage.getByText(`E2E audit ${suffix}`).click();
      await expect(inchargePage.getByLabel('Apply stocktake reason')).toBeVisible();
      await inchargePage.getByLabel('Apply stocktake reason').fill('Initial shelf count');
      await inchargePage.getByRole('button', { name: 'Apply Adjustments' }).click();

      await expect(inchargePage.getByText('Applied 1 item adjustment(s)')).toBeVisible();
    } finally {
      await attendantContext.close();
      await inchargeContext.close();
    }
  });

  test('/reports: Incharge previews Stock Register and exports XLSX', async ({ browser }) => {
    const context = await browser.newContext({
      storageState: states['seed.incharge@chitkara.edu.in'],
    });

    try {
      const page = await context.newPage();
      await page.goto('/reports');
      await expect(page.getByRole('heading', { name: 'Reports & Exports' })).toBeVisible();

      await page.getByRole('button', { name: 'Run Preview' }).click();
      await expect(page.getByRole('cell', { name: 'IOT01-ESP32-WROOM' })).toBeVisible();

      await page.getByRole('button', { name: 'Export XLSX' }).click();
      await expect(page.getByText(/Export job queued/)).toBeVisible();

      const downloadBtn = page.getByRole('button', { name: 'Download' }).first();
      await expect(downloadBtn).toBeVisible({ timeout: 15_000 });

      const [download] = await Promise.all([
        page.waitForEvent('download'),
        downloadBtn.click(),
      ]);
      expect(download.suggestedFilename()).toContain('.xlsx');
    } finally {
      await context.close();
    }
  });

  test('/settings/lab: Incharge updates loan defaults and grants Instructor permission override', async ({
    browser,
  }) => {
    const context = await browser.newContext({
      storageState: states['seed.incharge@chitkara.edu.in'],
    });
    const page = await context.newPage();
    await page.goto('/settings/lab');
    await expect(page.getByRole('heading', { name: 'Lab Settings & Staff' })).toBeVisible();

    const ctx = await getPrimaryLabContext(page);
    const originalSettings = await page.evaluate(
      async (labId) => (await fetch(`/api/labs/${labId}/settings`, { credentials: 'include' })).json(),
      ctx.labId,
    );

    try {
      const hourlyInput = page.getByLabel('Hourly Default (minutes)');
      await hourlyInput.fill('90');
      await page.getByRole('button', { name: 'Save Settings' }).click();
      await expect(page.getByText('Lab settings saved.')).toBeVisible();

      const instOption = await page
        .getByLabel('Select staff user')
        .locator('option', { hasText: 'seed.instructor@chitkara.edu.in' })
        .getAttribute('value');
      expect(instOption).toBeTruthy();

      await page.getByLabel('Select staff user').selectOption(instOption!);
      await page.getByLabel('Grant items.edit').check();
      await page.getByRole('button', { name: 'Save Staff Assignment' }).click();
      await expect(page.getByText('Staff role and overrides updated.')).toBeVisible();

      await page.reload();
      await expect(page.getByLabel('Hourly Default (minutes)')).toHaveValue('90');
      await expect(page.getByTestId('lab-staff-seed.instructor@chitkara.edu.in')).toContainText(
        'grant:items.edit',
      );
    } finally {
      await page.evaluate(
        async ({ labId, originalSettings }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          await fetch(`/api/labs/${labId}/settings`, {
            method: 'PUT',
            credentials: 'include',
            headers: {
              'Content-Type': 'application/json',
              'X-CSRF-TOKEN': csrf.requestToken,
              'Idempotency-Key': crypto.randomUUID(),
            },
            body: JSON.stringify({
              hourlyDefaultMin: originalSettings.hourlyDefaultMin,
              hourlyMaxExtensionMin: originalSettings.hourlyMaxExtensionMin,
              daysDefault: originalSettings.daysDefault,
              daysMax: originalSettings.daysMax,
              openTime: originalSettings.openTime,
              closeTime: originalSettings.closeTime,
              workingDays: originalSettings.workingDays,
            }),
          });
          const staff = await (
            await fetch(`/api/labs/${labId}/staff`, { credentials: 'include' })
          ).json();
          const inst = staff.find(
            (s: { email: string }) => s.email === 'seed.instructor@chitkara.edu.in',
          );
          if (inst) {
            await fetch(`/api/labs/${labId}/staff/${inst.userId}`, {
              method: 'PUT',
              credentials: 'include',
              headers: {
                'Content-Type': 'application/json',
                'X-CSRF-TOKEN': csrf.requestToken,
                'Idempotency-Key': crypto.randomUUID(),
              },
              body: JSON.stringify({ role: 'LabInstructor', overrides: [] }),
            });
          }
        },
        { labId: ctx.labId, originalSettings },
      );
      await context.close();
    }
  });

  test('/admin: SuperAdmin creates department, creates lab, and checks registry & backup status', async ({
    browser,
  }) => {
    const suffix = Date.now().toString().slice(-5);
    const deptCode = `D${suffix}`;
    const deptName = `E2E Dept ${suffix}`;
    const labCode = `LAB-${suffix}`;
    const context = await browser.newContext({
      storageState: states['admin@chitkara.edu.in'],
    });

    try {
      const page = await context.newPage();
      await page.goto('/admin');
      await expect(page.getByRole('heading', { name: 'Administration' })).toBeVisible();

      await page.getByLabel('Department code').fill(deptCode);
      await page.getByLabel('Department name').fill(deptName);
      await page.getByRole('button', { name: 'Create Department' }).click();
      await expect(page.getByTestId(`dept-row-${deptCode}`)).toBeVisible();

      await page.getByRole('button', { name: 'Labs & Lifecycle' }).click();
      await page.getByLabel('Lab code').fill(labCode);
      await page.getByLabel('Lab short code').fill(`S${suffix}`);
      await page.getByLabel('Lab name').fill(`E2E Lab ${suffix}`);
      await page.getByLabel('Lab location').fill('Block Z');
      await page.getByRole('button', { name: 'Create Laboratory' }).click();
      await expect(page.getByTestId(`lab-row-${labCode}`)).toBeVisible();

      await page.getByRole('button', { name: 'Registry & Backup Status' }).click();
      await expect(page.getByText('Student Registry Import Status')).toBeVisible();
      await expect(page.getByText('Google Drive (gdrive)')).toBeVisible();

      await page.reload();
      await expect(page.getByTestId(`dept-row-${deptCode}`)).toBeVisible();
    } finally {
      await context.close();
    }
  });

  test('/department: Department Head marks Incharge absent and performs fallback approval', async ({
    browser,
  }) => {
    const instructorContext = await browser.newContext({
      storageState: states['seed.instructor@chitkara.edu.in'],
    });
    const headContext = await browser.newContext({
      storageState: states['seed.department-head@chitkara.edu.in'],
    });
    const page = await headContext.newPage();

    try {
      const instructorPage = await instructorContext.newPage();
      await instructorPage.goto('/items');
      const ctx = await getPrimaryLabContext(instructorPage);

      const createdReq = await instructorPage.evaluate(
        async ({ labId, studentId, itemId }) => {
          const csrf = await (await fetch('/api/antiforgery', { credentials: 'include' })).json();
          const res = await fetch(`/api/labs/${labId}/issue-requests`, {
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
              identificationMethod: 'RollNoTyped',
              durationDays: 2,
              purpose: 'Fallback approval E2E',
              projectGuideEmail: 'guide@chitkara.edu.in',
              lines: [{ itemId, qty: 1 }],
            }),
          });
          if (!res.ok) throw new Error(`Failed to create Days request: ${res.status}`);
          return (await res.json()) as { id: string; referenceNumber: number };
        },
        { labId: ctx.labId, studentId: ctx.studentId, itemId: ctx.esp32ItemId },
      );

      await page.goto('/department');
      await expect(page.getByRole('heading', { name: 'Department Dashboard' })).toBeVisible();

      const iotRow = page.getByTestId('dept-lab-LAB-IOT-01');
      await expect(
        iotRow.getByRole('button', { name: /(Mark|Clear) Seed Lab Incharge/i }),
      ).toBeVisible();
      const markAbsentBtn = iotRow.getByRole('button', { name: /Mark Seed Lab Incharge absent 24h/i });
      if (await markAbsentBtn.isVisible()) {
        await markAbsentBtn.click();
      }
      await expect(iotRow.getByText('Incharge Absent (Fallback)')).toBeVisible();

      const formattedRef = `ISS-${String(createdReq.referenceNumber).padStart(6, '0')}`;
      await expect(page.getByText(formattedRef)).toBeVisible();
      await page.getByRole('button', { name: 'Approve (Fallback)' }).first().click();
      await expect(page.getByText('Fallback Days request decision recorded.')).toBeVisible();
    } finally {
      await page.getByRole('button', { name: /Clear Seed Lab Incharge/i }).click().catch(() => undefined);
      await instructorContext.close();
      await headContext.close();
    }
  });
});
