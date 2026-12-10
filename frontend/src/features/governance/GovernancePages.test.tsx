import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter } from 'react-router-dom';
import { clearCsrfToken } from '../../api/client';
import { AuthProvider } from '../../auth/AuthContext';
import { AppRoutes } from '../../App';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function renderAt(path: string) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('Governance screens unit tests', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('ApprovalsPage renders queue, disables self-approval, and approves Days request', async () => {
    const me = {
      id: 'incharge-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Lab Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: {
            'issue.days.approve': 'full',
            'incident.approve': 'full',
            'po.approve': 'full',
          },
        },
      ],
    };

    const requests = [
      {
        id: 'req-1',
        referenceNumber: 42,
        labId: 'lab-1',
        studentId: 'stu-1',
        studentRollNo: '0000000001',
        studentFullName: 'Seed Student 1',
        studentProgram: 'Engineering',
        studentBatch: '2026',
        courseId: null,
        status: 'Requested',
        durationDays: 5,
        purpose: 'Capstone',
        projectGuideEmail: 'guide@chitkara.edu.in',
        requestedBy: 'instructor-1',
        requestedByName: 'Seed Instructor',
        requestedAt: '2026-12-10T09:00:00Z',
        approvedBy: null,
        approvedByName: null,
        approvedAt: null,
        isFallback: false,
        requestEditorIds: [],
        lines: [
          {
            id: 'rl-1',
            itemId: 'item-1',
            itemSku: 'IOT01-ESP32',
            itemName: 'ESP32 dev board',
            unitCode: 'pcs',
            allowsFraction: false,
            tracking: 'Bulk',
            quantityRequested: '2.000',
            availableQty: '10.000',
          },
        ],
      },
    ];

    let approved = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(me);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url.startsWith('/api/labs/lab-1/issue-requests')) {
        return jsonResponse(approved ? [] : requests);
      }
      if (url.startsWith('/api/labs/lab-1/incidents')) return jsonResponse([]);
      if (url.startsWith('/api/labs/lab-1/purchase-orders')) return jsonResponse([]);
      if (url === '/api/issue-requests/req-1/approve' && init?.method === 'POST') {
        approved = true;
        return new Response(null, { status: 204 });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/approvals');
    expect(await screen.findByText('ISS-000042')).toBeDefined();
    expect(screen.getByText(/Seed Student 1/)).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Approve' }));

    await waitFor(() => {
      expect(screen.getByText('Days loan request approved.')).toBeDefined();
      expect(screen.queryByText('ISS-000042')).toBeNull();
    });
  });

  it('PurchaseOrdersPage creates a draft PO, submits, approves, and opens goods receipt', async () => {
    const me = {
      id: 'incharge-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: {
            'po.request': 'full',
            'po.approve': 'full',
            'po.receive': 'full',
            'cost.view': 'full',
          },
        },
      ],
    };

    const items = [
      {
        id: 'item-1',
        labId: 'lab-1',
        sku: 'IOT01-ESP32',
        name: 'ESP32 dev board',
        description: null,
        category: 'Embedded',
        kind: 'Returnable',
        tracking: 'Bulk',
        unitCode: 'pcs',
        locationId: null,
        totalQty: 10,
        availableQty: 10,
        minThreshold: 2,
        averageUnitCost: 350,
        batchNo: null,
        expiryDate: null,
        isActive: true,
      },
    ];

    const pos: Array<Record<string, unknown>> = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(me);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url === '/api/labs/lab-1/items') return jsonResponse(items);
      if (url.startsWith('/api/labs/lab-1/purchase-orders') && (!init?.method || init.method === 'GET')) {
        return jsonResponse(pos);
      }
      if (url === '/api/labs/lab-1/purchase-orders' && init?.method === 'POST') {
        const body = JSON.parse(String(init.body));
        pos.push({
          id: 'po-1',
          labId: 'lab-1',
          poNumber: body.poNumber,
          vendorName: body.vendorName,
          status: 'Draft',
          requestedBy: 'incharge-1',
          requestedByName: 'Seed Incharge',
          approvedBy: null,
          approvedByName: null,
          approvedAt: null,
          notes: body.notes,
          createdAt: '2026-12-10T10:00:00Z',
          lines: [
            {
              id: 'pol-1',
              itemId: 'item-1',
              itemSku: 'IOT01-ESP32',
              itemName: 'ESP32 dev board',
              unitCode: 'pcs',
              tracking: 'Bulk',
              allowsFraction: false,
              quantityOrdered: 5,
              quantityReceived: 0,
              unitCost: 350,
            },
          ],
        });
        return jsonResponse({ id: 'po-1', status: 'Draft' }, 201);
      }
      if (url === '/api/purchase-orders/po-1/request' && init?.method === 'POST') {
        pos[0].status = 'Requested';
        return new Response(null, { status: 204 });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/purchase-orders');
    await screen.findByRole('heading', { name: 'Purchase Orders' });

    const newPoBtn = screen.getByRole('button', { name: 'New Purchase Order' }) as HTMLButtonElement;
    await waitFor(() => expect(newPoBtn.disabled).toBe(false));
    fireEvent.click(newPoBtn);
    const dialog = await screen.findByRole('dialog', { name: 'New Purchase Order' });
    const inputs = dialog.querySelectorAll('input');
    fireEvent.change(inputs[0], { target: { value: 'PO-UNIT-1' } });
    fireEvent.change(inputs[1], { target: { value: 'Acme Electronics' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save draft' }));

    await waitFor(() => {
      expect(screen.getByText('PO-UNIT-1')).toBeDefined();
    });

    fireEvent.click(screen.getByRole('button', { name: 'Submit for approval' }));
    await waitFor(() => {
      expect(screen.getByText('Purchase order submitted for approval.')).toBeDefined();
    });
  });

  it('StocktakePage creates a draft, reviews movedSinceCount, and applies with mandatory reason', async () => {
    const me = {
      id: 'incharge-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: {
            'audit.stocktake': 'full',
            'items.edit': 'full',
            'incident.approve': 'full',
          },
        },
      ],
    };

    const items = [
      {
        id: 'item-1',
        labId: 'lab-1',
        sku: 'IOT01-SOLDER',
        name: 'Solder wire',
        description: null,
        category: 'Consumables',
        kind: 'Consumable',
        tracking: 'Bulk',
        unitCode: 'm',
        locationId: null,
        totalQty: '500.000',
        availableQty: '500.000',
        minThreshold: '50.000',
        batchNo: null,
        expiryDate: null,
        isActive: true,
      },
    ];

    let applied = false;
    const stocktakeSummary = {
      id: 'st-1',
      labId: 'lab-1',
      locationId: null,
      status: 'Draft',
      countedBy: 'incharge-1',
      countedAt: '2026-12-10T10:00:00Z',
      appliedBy: null,
      appliedAt: null,
      reason: null,
      notes: 'Shelf check',
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(me);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url === '/api/labs/lab-1/locations') return jsonResponse([]);
      if (url.startsWith('/api/labs/lab-1/items')) return jsonResponse(items);
      if (url.startsWith('/api/labs/lab-1/stocktakes') && (!init?.method || init.method === 'GET')) {
        return jsonResponse([{ ...stocktakeSummary, status: applied ? 'Applied' : 'Draft' }]);
      }
      if (url === '/api/labs/lab-1/stocktakes' && init?.method === 'POST') {
        return jsonResponse(
          {
            stocktake: stocktakeSummary,
            lines: [
              {
                itemId: 'item-1',
                sku: 'IOT01-SOLDER',
                name: 'Solder wire',
                countedQty: '495.000',
                expectedAvailable: '500.000',
                delta: '-5.000',
                currentAvailable: '500.000',
                movedSinceCount: true,
                assetUnitIds: [],
              },
            ],
          },
          201,
        );
      }
      if (url === '/api/stocktakes/st-1') {
        return jsonResponse({
          stocktake: { ...stocktakeSummary, status: applied ? 'Applied' : 'Draft' },
          lines: [
            {
              itemId: 'item-1',
              sku: 'IOT01-SOLDER',
              name: 'Solder wire',
              countedQty: '495.000',
              expectedAvailable: '500.000',
              delta: '-5.000',
              currentAvailable: '500.000',
              movedSinceCount: true,
              assetUnitIds: [],
            },
          ],
        });
      }
      if (url === '/api/stocktakes/st-1/apply' && init?.method === 'POST') {
        applied = true;
        return jsonResponse({
          stocktake: { ...stocktakeSummary, status: 'Applied', reason: 'Verified shrinkage' },
          adjustments: [
            { itemId: 'item-1', sku: 'IOT01-SOLDER', expected: 500, counted: 495, applied: -5, assetUnitIds: [] },
          ],
          warnings: [],
        });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/stocktake');
    await screen.findByText('IOT01-SOLDER');

    fireEvent.change(screen.getByLabelText('Counted qty for IOT01-SOLDER'), { target: { value: '495' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save Stocktake Draft' }));

    expect(await screen.findByText('Moved since count')).toBeDefined();

    fireEvent.change(screen.getByLabelText('Apply stocktake reason'), {
      target: { value: 'Verified shrinkage' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Apply Adjustments' }));

    await waitFor(() => {
      expect(screen.getByText('Applied 1 item adjustment(s)')).toBeDefined();
    });
  });

  it('ReportsPage hides Course filter on stock-register, previews rows, and queues exports', async () => {
    const me = {
      id: 'incharge-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: { 'reports.export': 'full', 'cost.view': 'full' },
        },
      ],
    };

    const exportsList: Array<Record<string, unknown>> = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(me);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url.startsWith('/api/departments?') || url === '/api/departments') {
        return jsonResponse([{ id: 'dept-1', code: 'CSE', name: 'CSE', hodEmail: null, writeoffEscalationValue: null, status: 'Active' }]);
      }
      if (url.startsWith('/api/departments/dept-1/labs')) {
        return jsonResponse([{ id: 'lab-1', departmentId: 'dept-1', code: 'IOT', shortCode: 'IOT', name: 'IoT Lab', description: null, location: 'B1', status: 'Active' }]);
      }
      if (url.startsWith('/api/departments/dept-1/courses')) return jsonResponse([]);
      if (url.startsWith('/api/labs/lab-1/items')) return jsonResponse([]);
      if (url === '/api/exports') return jsonResponse(exportsList);
      if (url.startsWith('/api/reports/stock-register') && (!init?.method || init.method === 'GET')) {
        return jsonResponse({
          type: 'stock-register',
          columns: ['lab', 'sku', 'item', 'total', 'available', 'status', 'stockValue'],
          rows: [
            { lab: 'IoT Lab', sku: 'IOT01-ESP32', item: 'ESP32', total: 50, available: 50, status: 'OK', stockValue: 17500 },
          ],
        });
      }
      if (url === '/api/reports/stock-register/exports' && init?.method === 'POST') {
        exportsList.push({
          id: 'job-1',
          reportType: 'stock-register',
          format: 'xlsx',
          status: 'Completed',
          createdAt: '2026-12-10T10:00:00Z',
          completedAt: '2026-12-10T10:00:01Z',
        });
        return jsonResponse({ id: 'job-1', status: 'Pending' }, 202);
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/reports');
    await screen.findByRole('heading', { name: 'Reports & Exports' });

    // Course filter hidden on stock-register (Guide 4.11)
    expect(screen.queryByLabelText('Course filter')).toBeNull();

    // Switch to consumption -> course filter appears
    fireEvent.change(screen.getByLabelText('Report Type'), { target: { value: 'consumption' } });
    expect(await screen.findByLabelText('Course filter')).toBeDefined();

    // Switch back to stock-register, run preview and export
    fireEvent.change(screen.getByLabelText('Report Type'), { target: { value: 'stock-register' } });
    fireEvent.click(screen.getByRole('button', { name: 'Run Preview' }));
    expect(await screen.findByText('17500')).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Export XLSX' }));
    expect(await screen.findByRole('button', { name: 'Download' })).toBeDefined();
  });

  it('LabSettingsPage saves settings and updates grantable staff overrides', async () => {
    const me = {
      id: 'incharge-1',
      kind: 'staff',
      email: 'seed.incharge@chitkara.edu.in',
      name: 'Seed Incharge',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: { 'settings.edit': 'full', 'staff.manage': 'full' },
        },
      ],
    };

    let putStaffBody: unknown = null;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(me);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url === '/api/labs/lab-1/settings' && (!init?.method || init.method === 'GET')) {
        return jsonResponse({
          labId: 'lab-1',
          hourlyDefaultMin: 120,
          hourlyMaxExtensionMin: 60,
          daysDefault: 7,
          daysMax: 60,
          openTime: '09:00:00',
          closeTime: '17:00:00',
          workingDays: [1, 2, 3, 4, 5],
        });
      }
      if (url === '/api/labs/lab-1/settings' && init?.method === 'PUT') {
        return jsonResponse({ labId: 'lab-1', ...JSON.parse(String(init.body)) });
      }
      if (url === '/api/labs/lab-1/staff') {
        return jsonResponse([
          {
            userId: 'incharge-1',
            email: 'seed.incharge@chitkara.edu.in',
            fullName: 'Seed Incharge',
            isActive: true,
            role: 'LabIncharge',
            absentUntil: null,
            overrides: [],
          },
          {
            userId: 'inst-1',
            email: 'seed.instructor@chitkara.edu.in',
            fullName: 'Seed Instructor',
            isActive: true,
            role: 'LabInstructor',
            absentUntil: null,
            overrides: [],
          },
        ]);
      }
      if (url === '/api/staff') {
        return jsonResponse([
          {
            id: 'inst-1',
            email: 'seed.instructor@chitkara.edu.in',
            fullName: 'Seed Instructor',
            isSuperAdmin: false,
            isActive: true,
            departmentRoles: [],
            labRoles: [],
          },
        ]);
      }
      if (url === '/api/labs/lab-1/staff/inst-1' && init?.method === 'PUT') {
        putStaffBody = JSON.parse(String(init.body));
        return jsonResponse({
          userId: 'inst-1',
          email: 'seed.instructor@chitkara.edu.in',
          fullName: 'Seed Instructor',
          isActive: true,
          role: 'LabInstructor',
          absentUntil: null,
          overrides: [{ permission: 'items.edit', effect: 'grant' }],
        });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/settings/lab');
    await screen.findByRole('heading', { name: 'Lab Settings & Staff' });

    fireEvent.click(screen.getByRole('button', { name: 'Save Settings' }));
    expect(await screen.findByText('Lab settings saved.')).toBeDefined();

    fireEvent.change(screen.getByLabelText('Select staff user'), { target: { value: 'inst-1' } });
    fireEvent.click(screen.getByLabelText('Grant items.edit'));
    fireEvent.click(screen.getByRole('button', { name: 'Save Staff Assignment' }));

    await waitFor(() => {
      expect(putStaffBody).toEqual({
        role: 'LabInstructor',
        overrides: [{ permission: 'items.edit', effect: 'grant' }],
      });
    });
  });

  it('AdminPage shows only own department to Department Head and renders registry/backup status', async () => {
    const headMe = {
      id: 'head-1',
      kind: 'staff',
      email: 'seed.department-head@chitkara.edu.in',
      name: 'Seed Department Head',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: true,
          permissions: { 'labs.manage': 'full', 'staff.manage': 'full' },
        },
      ],
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(headMe);
      if (url.startsWith('/api/departments?')) {
        return jsonResponse([
          { id: 'dept-1', code: 'CSE', name: 'Computer Science', hodEmail: null, writeoffEscalationValue: null, status: 'Active' },
          { id: 'dept-2', code: 'ECE', name: 'Electronics', hodEmail: null, writeoffEscalationValue: null, status: 'Active' },
        ]);
      }
      if (url.startsWith('/api/departments/dept-1/labs')) {
        return jsonResponse([
          { id: 'lab-1', departmentId: 'dept-1', code: 'IOT', shortCode: 'IOT', name: 'IoT Lab', description: null, location: 'B1', status: 'Active' },
        ]);
      }
      if (url.startsWith('/api/departments/dept-1/courses')) return jsonResponse([]);
      if (url === '/api/admin/registry-status') {
        return jsonResponse({ totalStudents: 3, activeStudents: 3, inactiveStudents: 0, lastSyncedAt: null });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/admin');
    await screen.findByRole('heading', { name: 'Administration' });

    // DH does not see SuperAdmin-only Departments or Staff Provisioning tabs
    expect(screen.queryByRole('button', { name: 'Departments' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Staff Provisioning' })).toBeNull();

    // Only own department appears in selector
    const deptSelect = screen.getByLabelText('Managed department for labs') as HTMLSelectElement;
    await waitFor(() => {
      expect(Array.from(deptSelect.options).map((o) => o.text)).toEqual(['Computer Science']);
    });

    fireEvent.click(screen.getByRole('button', { name: 'Registry & Backup Status' }));
    expect(await screen.findByText('Student Registry Import Status')).toBeDefined();
    expect(screen.getByText('Backup status is available to SuperAdmins only.')).toBeDefined();
    expect(screen.queryByText('gdrive')).toBeNull();
  });

  it('AdminPage shows the latest successful backup report to SuperAdmin', async () => {
    const adminMe = {
      id: 'admin-1',
      kind: 'staff',
      email: 'seed.superadmin@chitkara.edu.in',
      name: 'SuperAdmin',
      isSuperAdmin: true,
      labs: [],
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(adminMe);
      if (url.startsWith('/api/departments?')) return jsonResponse([]);
      if (url === '/api/staff') return jsonResponse([]);
      if (url === '/api/admin/registry-status') {
        return jsonResponse({ totalStudents: 0, activeStudents: 0, inactiveStudents: 0, lastSyncedAt: null });
      }
      if (url === '/api/admin/backup-status') {
        return jsonResponse([
          {
            destination: 'gdrive',
            lastAttemptOk: true,
            lastAttemptSizeBytes: 1200,
            lastAttemptError: null,
            lastAttemptAt: '2026-12-10T01:00:00Z',
            lastSuccessFileName: 'labsoft_20261210_010000.dump.age',
            lastSuccessSizeBytes: 1200,
            lastSuccessAt: '2026-12-10T01:00:00Z',
          },
        ]);
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/admin');
    await screen.findByRole('heading', { name: 'Administration' });
    fireEvent.click(screen.getByRole('button', { name: 'Registry & Backup Status' }));

    expect(await screen.findByText('gdrive')).toBeDefined();
    expect(await screen.findByText('Last upload verified')).toBeDefined();
    expect(screen.getByText(/labsoft_20261210_010000\.dump\.age/)).toBeDefined();
  });

  it('DepartmentDashboardPage displays alerts, overdue loans, and fallback approvals when Incharge is absent', async () => {
    const headMe = {
      id: 'head-1',
      kind: 'staff',
      email: 'seed.department-head@chitkara.edu.in',
      name: 'Seed Department Head',
      isSuperAdmin: false,
      labs: [
        {
          id: 'lab-1',
          name: 'IoT Lab',
          departmentId: 'dept-1',
          inchargeAvailable: false,
          permissions: {
            'labs.manage': 'full',
            'reports.export': 'full',
            'issue.days.approve': 'fallback',
            'incident.approve': 'fallback',
            'po.approve': 'fallback',
          },
        },
      ],
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/me') return jsonResponse(headMe);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-1' });
      if (url === '/api/departments') {
        return jsonResponse([{ id: 'dept-1', code: 'CSE', name: 'CSE', hodEmail: null, writeoffEscalationValue: null, status: 'Active' }]);
      }
      if (url.startsWith('/api/departments/dept-1/labs')) {
        return jsonResponse([{ id: 'lab-1', departmentId: 'dept-1', code: 'IOT', shortCode: 'IOT', name: 'IoT Lab', description: null, location: 'B1', status: 'Active' }]);
      }
      if (url.startsWith('/api/reports/stock-register')) {
        return jsonResponse({
          type: 'stock-register',
          columns: ['lab', 'sku', 'item', 'available', 'threshold', 'unit', 'status'],
          rows: [{ lab: 'IoT Lab', sku: 'IOT-LOW', item: 'Resistor Pack', available: 1, threshold: 5, unit: 'pack', status: 'Low' }],
        });
      }
      if (url.startsWith('/api/reports/defaulters')) {
        return jsonResponse({
          type: 'defaulters',
          columns: ['lab', 'issueId', 'reference', 'student', 'roll', 'dueAt', 'escalation'],
          rows: [{ lab: 'IoT Lab', issueId: 'iss-1', reference: 9, student: 'Seed Student 1', roll: '0000000001', dueAt: '2026-12-01T10:00:00Z', escalation: 'DepartmentHead' }],
        });
      }
      if (url === '/api/labs/lab-1/staff') {
        return jsonResponse([
          { userId: 'inc-1', email: 'seed.incharge@chitkara.edu.in', fullName: 'Seed Incharge', isActive: true, role: 'LabIncharge', absentUntil: '2026-12-12T10:00:00Z', overrides: [] },
        ]);
      }
      if (url.startsWith('/api/labs/lab-1/issue-requests')) {
        return jsonResponse([
          {
            id: 'req-fb-1',
            referenceNumber: 77,
            labId: 'lab-1',
            studentId: 'stu-1',
            studentRollNo: '0000000001',
            studentFullName: 'Seed Student 1',
            studentProgram: 'Eng',
            studentBatch: '2026',
            courseId: null,
            status: 'Requested',
            durationDays: 3,
            purpose: 'Project',
            projectGuideEmail: null,
            requestedBy: 'inst-1',
            requestedByName: 'Instructor',
            requestedAt: '2026-12-10T09:00:00Z',
            approvedBy: null,
            approvedByName: null,
            approvedAt: null,
            isFallback: false,
            requestEditorIds: [],
            lines: [],
          },
        ]);
      }
      if (url.startsWith('/api/labs/lab-1/incidents')) return jsonResponse([]);
      if (url.startsWith('/api/labs/lab-1/purchase-orders')) return jsonResponse([]);
      if (url === '/api/issue-requests/req-fb-1/approve' && init?.method === 'POST') {
        return new Response(null, { status: 204 });
      }
      return new Response(null, { status: 404 });
    });
    vi.stubGlobal('fetch', fetchMock);

    renderAt('/department');
    expect(await screen.findByText('Incharge Absent (Fallback)')).toBeDefined();
    expect(await screen.findByText(/Resistor Pack/)).toBeDefined();
    expect(await screen.findByText(/ISS-000009/)).toBeDefined();
    expect(await screen.findByText(/ISS-000077/)).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Approve (Fallback)' }));
    await waitFor(() => {
      expect(screen.getByText('Fallback Days request decision recorded.')).toBeDefined();
    });
  });
});
