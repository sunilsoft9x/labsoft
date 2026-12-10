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

function renderDesk() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/desk']}>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

const ME_ATTENDANT = {
  id: 'staff-1',
  kind: 'staff',
  email: 'seed.attendant@chitkara.edu.in',
  name: 'Seed Lab Attendant',
  isSuperAdmin: false,
  labs: [
    {
      id: 'lab-1',
      name: 'IoT Lab',
      departmentId: 'dept-1',
      inchargeAvailable: true,
      permissions: { 'issue.hourly': 'full', 'return.process': 'full' },
    },
  ],
};

describe('DeskPage', () => {
  beforeEach(() => {
    clearCsrfToken();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  it('completes keyboard checkout with course selection and shows ISS reference', async () => {
    let capturedIssueBody: Record<string, unknown> | null = null;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-desk' });
      if (url === '/api/units') {
        return jsonResponse([
          { code: 'pcs', label: 'pieces', allowsFraction: false },
          { code: 'm', label: 'metres', allowsFraction: true },
        ]);
      }
      if (url === '/api/labs/lab-1/settings') {
        return jsonResponse({
          labId: 'lab-1',
          hourlyDefaultMin: 120,
          hourlyMaxExtensionMin: 60,
          daysDefault: 7,
          daysMax: 60,
          openTime: '09:00:00',
          closeTime: '17:00:00',
          workingDays: [1, 2, 3, 4, 5, 6],
        });
      }
      if (url === '/api/labs/lab-1/courses') {
        return jsonResponse([
          {
            labId: 'lab-1',
            courseId: 'course-1',
            isPrimary: true,
            courseCode: 'IOT-101',
            courseName: 'Embedded Systems',
            isActive: true,
          },
          {
            labId: 'lab-1',
            courseId: 'course-inactive',
            isPrimary: false,
            courseCode: 'OLD-999',
            courseName: 'Inactive Course',
            isActive: false,
          },
        ]);
      }
      if (url === '/api/labs/lab-1/scan/0000000001') {
        return jsonResponse({
          type: 'student',
          student: {
            id: 'stu-1',
            rollNo: '0000000001',
            fullName: 'Seed Student 1',
            program: 'Engineering',
            batch: '2026',
          },
        });
      }
      if (url === '/api/students/lookup?roll=0000000001') {
        return jsonResponse({
          id: 'stu-1',
          rollNo: '0000000001',
          fullName: 'Seed Student 1',
          email: 'seed.student1@chitkara.edu.in',
          program: 'Engineering',
          batch: '2026',
          semester: 1,
          activeHolds: [],
          openIssues: [],
        });
      }
      if (url === '/api/labs/lab-1/scan/LS1%3AI%3AIOT01-ESP32-WROOM') {
        return jsonResponse({
          type: 'item',
          item: {
            id: 'item-esp32',
            labId: 'lab-1',
            sku: 'IOT01-ESP32-WROOM',
            name: 'ESP32 dev board',
            description: null,
            category: 'Embedded',
            kind: 'Returnable',
            tracking: 'Bulk',
            unitCode: 'pcs',
            locationId: null,
            totalQty: 50,
            availableQty: 50,
            minThreshold: 0,
            batchNo: null,
            expiryDate: null,
            isActive: true,
          },
        });
      }
      if (url === '/api/labs/lab-1/scan/LS1%3AA%3ADSO-TEK-0001') {
        return jsonResponse({
          type: 'asset',
          assetUnit: {
            id: 'asset-1',
            itemId: 'item-dso',
            labId: 'lab-1',
            assetTag: 'DSO-TEK-0001',
            serialNo: 'SN-1',
            status: 'Available',
            itemSku: 'IOT01-DSO-TBS1102',
            itemName: 'Tektronix 100 MHz DSO',
          },
        });
      }
      if (url === '/api/labs/lab-1/issues' && method === 'POST') {
        capturedIssueBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        return jsonResponse(
          {
            id: 'issue-1',
            referenceNumber: 123,
            dueAt: '2026-12-10T08:00:00Z',
          },
          201,
        );
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    renderDesk();

    const scanInput = await screen.findByTestId('scan-input');
    expect(screen.queryByRole('button', { name: /Days/i })).toBeNull();

    // Only active mapped courses appear
    expect(await screen.findByRole('option', { name: /IOT-101 — Embedded Systems/ })).toBeDefined();
    expect(screen.queryByRole('option', { name: /Inactive Course/ })).toBeNull();

    // Select mapped course
    fireEvent.change(screen.getByLabelText('Course'), { target: { value: 'course-1' } });

    // Scan student
    fireEvent.change(scanInput, { target: { value: '0000000001' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('Seed Student 1')).toBeDefined();

    // Scan bulk item
    fireEvent.change(scanInput, { target: { value: 'LS1:I:IOT01-ESP32-WROOM' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('ESP32 dev board')).toBeDefined();

    // F2 focuses quantity input; reject fractional pcs then set 2
    fireEvent.keyDown(window, { key: 'F2' });
    const qtyInput = screen.getByLabelText('Quantity for ESP32 dev board');
    expect(document.activeElement).toBe(qtyInput);
    fireEvent.change(qtyInput, { target: { value: '1.5' } });
    expect(screen.getByText('Whole number required')).toBeDefined();
    fireEvent.change(qtyInput, { target: { value: '2' } });
    fireEvent.keyDown(qtyInput, { key: 'Enter' });

    // Scan serialised asset
    fireEvent.change(scanInput, { target: { value: 'LS1:A:DSO-TEK-0001' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('Tektronix 100 MHz DSO')).toBeDefined();

    // Confirm with F9
    fireEvent.keyDown(window, { key: 'F9' });

    await waitFor(() => {
      expect(capturedIssueBody).not.toBeNull();
    });
    expect(capturedIssueBody!.studentId).toBe('stu-1');
    expect(capturedIssueBody!.courseId).toBe('course-1');
    expect(capturedIssueBody!.lines).toEqual([
      { itemId: 'item-esp32', qty: 2, assetUnitId: null },
      { itemId: 'item-dso', qty: 1, assetUnitId: 'asset-1' },
    ]);

    expect(await screen.findByText('ISS-000123')).toBeDefined();
    expect(screen.queryByText('Seed Student 1')).toBeNull();
  });

  it('blocks issuing to a student with an active hold and displays 409 limit_exceeded while keeping basket intact', async () => {
    const idempotencyKeys: string[] = [];
    let failNextIssue = true;

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/me') return jsonResponse(ME_ATTENDANT);
      if (url === '/api/antiforgery') return jsonResponse({ requestToken: 'csrf-desk' });
      if (url === '/api/units') return jsonResponse([{ code: 'pcs', label: 'pieces', allowsFraction: false }]);
      if (url === '/api/labs/lab-1/settings') {
        return jsonResponse({
          labId: 'lab-1',
          hourlyDefaultMin: 120,
          hourlyMaxExtensionMin: 60,
          daysDefault: 7,
          daysMax: 60,
          openTime: '09:00:00',
          closeTime: '17:00:00',
          workingDays: [1, 2, 3, 4, 5, 6],
        });
      }
      if (url === '/api/labs/lab-1/courses') return jsonResponse([]);
      if (url === '/api/labs/lab-1/scan/0000000002') {
        return jsonResponse({
          type: 'student',
          student: {
            id: 'stu-2',
            rollNo: '0000000002',
            fullName: 'Held Student',
            program: 'Engineering',
            batch: '2026',
          },
        });
      }
      if (url === '/api/students/lookup?roll=0000000002') {
        return jsonResponse({
          id: 'stu-2',
          rollNo: '0000000002',
          fullName: 'Held Student',
          email: 'seed.student2@chitkara.edu.in',
          program: 'Engineering',
          batch: '2026',
          semester: 1,
          activeHolds: [{ labId: null, reason: 0, placedAt: '2026-12-09T10:00:00Z' }],
          openIssues: [],
        });
      }
      if (url === '/api/labs/lab-1/scan/0000000001') {
        return jsonResponse({
          type: 'student',
          student: {
            id: 'stu-1',
            rollNo: '0000000001',
            fullName: 'Clear Student',
            program: 'Engineering',
            batch: '2026',
          },
        });
      }
      if (url === '/api/students/lookup?roll=0000000001') {
        return jsonResponse({
          id: 'stu-1',
          rollNo: '0000000001',
          fullName: 'Clear Student',
          email: 'seed.student1@chitkara.edu.in',
          program: 'Engineering',
          batch: '2026',
          semester: 1,
          activeHolds: [],
          openIssues: [],
        });
      }
      if (url === '/api/labs/lab-1/scan/LS1%3AI%3AIOT01-ESP32-WROOM') {
        return jsonResponse({
          type: 'item',
          item: {
            id: 'item-esp32',
            labId: 'lab-1',
            sku: 'IOT01-ESP32-WROOM',
            name: 'ESP32 dev board',
            description: null,
            category: 'Embedded',
            kind: 'Returnable',
            tracking: 'Bulk',
            unitCode: 'pcs',
            locationId: null,
            totalQty: 50,
            availableQty: 50,
            minThreshold: 0,
            batchNo: null,
            expiryDate: null,
            isActive: true,
          },
        });
      }
      if (url === '/api/labs/lab-1/issues' && method === 'POST') {
        const headers = new Headers(init?.headers);
        idempotencyKeys.push(headers.get('Idempotency-Key') ?? '');
        if (failNextIssue) {
          failNextIssue = false;
          return new Response(
            JSON.stringify({
              title: 'limit_exceeded',
              status: 409,
              detail: 'The limit for ESP32 dev board is 2; 2 is already out.',
              itemName: 'ESP32 dev board',
              limit: 2,
              outstanding: 2,
            }),
            { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
          );
        }
        return jsonResponse(
          { id: 'issue-2', referenceNumber: 124, dueAt: '2026-12-10T08:00:00Z' },
          201,
        );
      }
      return jsonResponse({}, 404);
    });

    vi.stubGlobal('fetch', fetchMock);
    renderDesk();

    const scanInput = await screen.findByTestId('scan-input');

    // Scan held student + item
    fireEvent.change(scanInput, { target: { value: '0000000002' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByRole('alert', { name: 'Student hold blocker' })).toBeDefined();

    fireEvent.change(scanInput, { target: { value: 'LS1:I:IOT01-ESP32-WROOM' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('ESP32 dev board')).toBeDefined();

    const confirmBtn = screen.getByRole('button', { name: 'Confirm Issue (F9)' }) as HTMLButtonElement;
    expect(confirmBtn.disabled).toBe(true);
    fireEvent.keyDown(window, { key: 'F9' });
    expect(idempotencyKeys).toHaveLength(0);

    // Replace with clear student and test 409 limit_exceeded keeps basket intact & reuses Idempotency-Key on retry
    fireEvent.change(scanInput, { target: { value: '0000000001' } });
    fireEvent.submit(scanInput.closest('form')!);
    expect(await screen.findByText('Clear Student')).toBeDefined();
    expect(confirmBtn.disabled).toBe(false);

    fireEvent.keyDown(window, { key: 'F9' });
    const errorAlert = await screen.findByRole('alert', { name: 'Issue submission error' });
    expect(errorAlert.textContent).toContain('ESP32 dev board');
    expect(errorAlert.textContent).toContain('2');
    // Basket stays intact
    expect(screen.getByText('ESP32 dev board')).toBeDefined();

    // Retry immediately -> reuses exact same Idempotency-Key
    fireEvent.keyDown(window, { key: 'F9' });
    expect(await screen.findByText('ISS-000124')).toBeDefined();
    expect(idempotencyKeys).toHaveLength(2);
    expect(idempotencyKeys[0]).toBe(idempotencyKeys[1]);
  });
});
