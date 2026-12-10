import { useEffect, useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  listDepartmentCourses,
  listDepartmentLabs,
  listDepartments,
  listReportExports,
  pollOrDownloadExport,
  previewReport,
  queueReportExport,
} from '../../api/governance';
import { listItems } from '../../api/inventory';
import {
  ApiError,
  Course,
  Department,
  Item,
  Lab,
  ReportExportSummary,
  ReportFilters,
  ReportResponse,
  ReportType,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { hasLabPermission } from '../../auth/permissions';
import { formatIstDateTime } from '../../lib/time';

const REPORT_TYPES: Array<{ value: ReportType; label: string; supportsCourse: boolean }> = [
  { value: 'stock-register', label: 'Stock Register (As-Of Snapshot)', supportsCourse: false },
  { value: 'item-ledger', label: 'Item Ledger', supportsCourse: false },
  { value: 'defaulters', label: 'Defaulters & Holds', supportsCourse: true },
  { value: 'consumption', label: 'Consumption & Burn Rate', supportsCourse: true },
  { value: 'incidents', label: 'Incidents & Write-Offs', supportsCourse: true },
  { value: 'procurement', label: 'Procurement (POs)', supportsCourse: false },
];

function getErr(err: unknown, fallback: string): string {
  if (err instanceof ApiError) return err.message;
  if (err instanceof Error) return err.message;
  return fallback;
}

function formatCellValue(key: string, value: unknown): string {
  if (value === null || value === undefined) return '—';
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  if (typeof value === 'string' && /(At|at)$/.test(key) && !Number.isNaN(Date.parse(value))) {
    return formatIstDateTime(value);
  }
  return String(value);
}

export function ReportsPage() {
  const { me, activeLab } = useAuth();
  const queryClient = useQueryClient();

  const [reportType, setReportType] = useState<ReportType>('stock-register');
  const [departmentId, setDepartmentId] = useState<string>(activeLab?.departmentId ?? '');
  const [labId, setLabId] = useState<string>(activeLab?.id ?? '');
  const [courseId, setCourseId] = useState<string>('');
  const [itemId, setItemId] = useState<string>('');
  const [category, setCategory] = useState<string>('');
  const [session, setSession] = useState<'' | 'Odd' | 'Even'>('');
  const [academicYear, setAcademicYear] = useState<string>('');
  const [fromDate, setFromDate] = useState<string>('');
  const [toDate, setToDate] = useState<string>('');

  const [previewData, setPreviewData] = useState<ReportResponse | null>(null);
  const [banner, setBanner] = useState<{ kind: 'success' | 'error'; message: string } | null>(null);

  const reportMeta = REPORT_TYPES.find((r) => r.value === reportType)!;
  const canExport = Boolean(
    me?.isSuperAdmin || hasLabPermission(activeLab, 'reports.export', ['full']),
  );

  const departmentsQuery = useQuery({
    queryKey: ['departments', 'incl-archived'],
    queryFn: () => listDepartments(true),
  });

  const labsQuery = useQuery({
    queryKey: ['department-labs', departmentId, 'incl-archived'],
    queryFn: () => listDepartmentLabs(departmentId, true),
    enabled: Boolean(departmentId),
  });

  const coursesQuery = useQuery({
    queryKey: ['department-courses', departmentId],
    queryFn: () => listDepartmentCourses(departmentId),
    enabled: Boolean(departmentId) && reportMeta.supportsCourse,
  });

  const itemsQuery = useQuery({
    queryKey: ['lab-items', labId, 'report-select'],
    queryFn: () => listItems(labId),
    enabled: Boolean(labId),
  });

  const exportsQuery = useQuery({
    queryKey: ['report-exports'],
    queryFn: listReportExports,
    refetchInterval: (query) => {
      const data = query.state.data as ReportExportSummary[] | undefined;
      return data?.some((job) => job.status === 'Pending' || job.status === 'Running') ? 1500 : false;
    },
  });

  useEffect(() => {
    if (!reportMeta.supportsCourse) {
      setCourseId('');
    }
  }, [reportMeta.supportsCourse]);

  const currentFilters = useMemo<ReportFilters>(() => {
    const filters: ReportFilters = {};
    if (departmentId) filters.departmentId = departmentId;
    if (labId) filters.labId = labId;
    if (reportMeta.supportsCourse && courseId) filters.courseId = courseId;
    if (itemId) filters.itemId = itemId;
    if (category.trim()) filters.category = category.trim();
    if (fromDate) filters.from = `${fromDate}T00:00:00+05:30`;
    if (toDate) filters.to = `${toDate}T23:59:59+05:30`;
    if (session && academicYear.trim()) {
      filters.session = session;
      filters.academicYear = academicYear.trim();
    }
    return filters;
  }, [
    departmentId,
    labId,
    reportMeta.supportsCourse,
    courseId,
    itemId,
    category,
    fromDate,
    toDate,
    session,
    academicYear,
  ]);

  const previewMutation = useMutation({
    mutationFn: () => previewReport(reportType, currentFilters),
    onSuccess: (data) => {
      setBanner(null);
      setPreviewData(data);
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to load report preview.') }),
  });

  const exportMutation = useMutation({
    mutationFn: (format: 'xlsx' | 'pdf') => queueReportExport(reportType, format, currentFilters),
    onSuccess: async (job) => {
      setBanner({ kind: 'success', message: `Export job queued (${job.status}).` });
      await queryClient.invalidateQueries({ queryKey: ['report-exports'] });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Failed to queue export.') }),
  });

  const downloadMutation = useMutation({
    mutationFn: (jobId: string) => pollOrDownloadExport(jobId),
    onSuccess: async (res) => {
      if (res.kind === 'status') {
        setBanner({ kind: 'success', message: `Export status: ${res.status}` });
        await queryClient.invalidateQueries({ queryKey: ['report-exports'] });
        return;
      }
      const url = URL.createObjectURL(res.blob);
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = res.filename;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      URL.revokeObjectURL(url);
      setBanner({ kind: 'success', message: `Downloaded ${res.filename}.` });
    },
    onError: (err) => setBanner({ kind: 'error', message: getErr(err, 'Download failed.') }),
  });

  const departments: Department[] = departmentsQuery.data ?? [];
  const labs: Lab[] = labsQuery.data ?? [];
  const courses: Course[] = coursesQuery.data ?? [];
  const items: Item[] = itemsQuery.data ?? [];
  const exportsList: ReportExportSummary[] = exportsQuery.data ?? [];

  const hasEstimatedCost = Boolean(
    previewData?.rows.some((row) => row.costEstimated === true),
  );

  return (
    <section className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Reports & Exports</h1>
        <p className="text-sm text-slate-600">
          Preview operational reports and export XLSX or PDF packs filtered by lab, period, and academic session.
        </p>
      </div>

      {banner && (
        <div
          role={banner.kind === 'error' ? 'alert' : 'status'}
          className={`rounded-xl border p-4 text-sm ${
            banner.kind === 'error'
              ? 'border-red-200 bg-red-50 text-red-800'
              : 'border-emerald-200 bg-emerald-50 text-emerald-800'
          }`}
        >
          {banner.message}
        </div>
      )}

      {/* Filters Card */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-4">
        <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-3">
          <label className="text-xs">
            <span className="font-medium text-slate-600">Report Type</span>
            <select
              aria-label="Report Type"
              value={reportType}
              onChange={(e) => {
                setReportType(e.target.value as ReportType);
                setPreviewData(null);
              }}
              className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              {REPORT_TYPES.map((type) => (
                <option key={type.value} value={type.value}>
                  {type.label}
                </option>
              ))}
            </select>
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">Department</span>
            <select
              aria-label="Department filter"
              value={departmentId}
              onChange={(e) => {
                setDepartmentId(e.target.value);
                setLabId('');
                setCourseId('');
                setItemId('');
              }}
              className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              <option value="">All visible departments</option>
              {departments.map((dept) => (
                <option key={dept.id} value={dept.id}>
                  {dept.name}
                  {dept.status === 'Archived' ? ' (archived)' : ''}
                </option>
              ))}
            </select>
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">Laboratory</span>
            <select
              aria-label="Lab filter"
              value={labId}
              onChange={(e) => {
                setLabId(e.target.value);
                setItemId('');
              }}
              className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              <option value="">All visible labs</option>
              {(departmentId ? labs : me?.labs ?? []).map((lab) => (
                <option key={lab.id} value={lab.id}>
                  {lab.name}
                  {'status' in lab && lab.status === 'Archived' ? ' (archived)' : ''}
                </option>
              ))}
            </select>
          </label>

          {reportMeta.supportsCourse && (
            <label className="text-xs">
              <span className="font-medium text-slate-600">Course</span>
              <select
                aria-label="Course filter"
                value={courseId}
                onChange={(e) => setCourseId(e.target.value)}
                className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
              >
                <option value="">All courses</option>
                {courses.map((course) => (
                  <option key={course.id} value={course.id}>
                    {course.courseCode} — {course.courseName}
                  </option>
                ))}
              </select>
            </label>
          )}

          <label className="text-xs">
            <span className="font-medium text-slate-600">
              Item {reportType === 'item-ledger' ? '(required)' : '(optional)'}
            </span>
            <select
              aria-label="Item filter"
              value={itemId}
              onChange={(e) => setItemId(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              <option value="">{labId ? 'All items' : 'Select a lab first'}</option>
              {items.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.sku} — {item.name}
                </option>
              ))}
            </select>
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">Category</span>
            <input
              type="text"
              aria-label="Category filter"
              placeholder="e.g. Embedded"
              value={category}
              onChange={(e) => setCategory(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
            />
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">Academic Session</span>
            <select
              aria-label="Session filter"
              value={session}
              onChange={(e) => setSession(e.target.value as '' | 'Odd' | 'Even')}
              className="mt-1 w-full rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm"
            >
              <option value="">Any</option>
              <option value="Odd">Odd (1 Jul – 31 Dec)</option>
              <option value="Even">Even (1 Jan – 30 Jun)</option>
            </select>
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">Academic Year</span>
            <input
              type="text"
              aria-label="Academic year"
              placeholder="YYYY-YY (e.g. 2026-27)"
              value={academicYear}
              onChange={(e) => setAcademicYear(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
            />
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">From (IST)</span>
            <input
              type="date"
              aria-label="From date"
              value={fromDate}
              onChange={(e) => setFromDate(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
            />
          </label>

          <label className="text-xs">
            <span className="font-medium text-slate-600">To (IST)</span>
            <input
              type="date"
              aria-label="To date"
              value={toDate}
              onChange={(e) => setToDate(e.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-2.5 py-1.5 text-sm"
            />
          </label>
        </div>

        <div className="flex flex-wrap items-center gap-3 pt-1">
          <button
            type="button"
            disabled={previewMutation.isPending}
            onClick={() => previewMutation.mutate()}
            className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700 disabled:opacity-50 cursor-pointer"
          >
            {previewMutation.isPending ? 'Loading preview...' : 'Run Preview'}
          </button>

          {canExport && (
            <>
              <button
                type="button"
                disabled={exportMutation.isPending}
                onClick={() => exportMutation.mutate('xlsx')}
                className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50 cursor-pointer"
              >
                Export XLSX
              </button>
              <button
                type="button"
                disabled={exportMutation.isPending}
                onClick={() => exportMutation.mutate('pdf')}
                className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50 cursor-pointer"
              >
                Export PDF
              </button>
            </>
          )}
        </div>
      </div>

      {/* Preview Table */}
      {previewData && (
        <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
          <div className="flex items-center justify-between">
            <h2 className="text-lg font-semibold text-slate-900">
              Preview: {reportMeta.label} ({previewData.rows.length} rows)
            </h2>
          </div>

          {previewData.rows.length === 0 ? (
            <p className="text-sm text-slate-500">No rows matched the selected filters.</p>
          ) : (
            <div className="overflow-x-auto border border-slate-200 rounded-lg">
              <table className="w-full text-sm text-left">
                <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                  <tr>
                    {previewData.columns.map((col) => (
                      <th key={col} className="py-2 px-3">
                        {col}
                      </th>
                    ))}
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {previewData.rows.map((row, idx) => (
                    <tr key={idx}>
                      {previewData.columns.map((col) => (
                        <td key={col} className="py-2 px-3 whitespace-nowrap">
                          {formatCellValue(col, row[col])}
                        </td>
                      ))}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {hasEstimatedCost && (
            <p className="text-xs text-amber-700">
              * Rows marked costEstimated use the item&apos;s current average cost because historical cost was not recorded on older ledger entries.
            </p>
          )}
        </div>
      )}

      {/* Export Jobs */}
      <div className="rounded-xl bg-white border border-slate-200 p-5 space-y-3">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">Recent Export Jobs</h2>
          <button
            type="button"
            onClick={() => void queryClient.invalidateQueries({ queryKey: ['report-exports'] })}
            className="text-xs font-medium text-indigo-600 hover:text-indigo-700 cursor-pointer"
          >
            Refresh
          </button>
        </div>

        {exportsList.length === 0 ? (
          <p className="text-sm text-slate-500">No exports queued yet.</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-sm text-left">
              <thead className="bg-slate-50 text-xs uppercase text-slate-500">
                <tr>
                  <th className="py-2 px-3">Report</th>
                  <th className="py-2 px-3">Format</th>
                  <th className="py-2 px-3">Status</th>
                  <th className="py-2 px-3">Requested</th>
                  <th className="py-2 px-3">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {exportsList.map((job) => (
                  <tr key={job.id} data-testid={`export-job-${job.id}`}>
                    <td className="py-2 px-3 font-medium">{job.reportType}</td>
                    <td className="py-2 px-3 uppercase text-xs">{job.format}</td>
                    <td className="py-2 px-3">
                      <span
                        className={`rounded-full px-2 py-0.5 text-xs font-medium ${
                          job.status === 'Completed'
                            ? 'bg-emerald-100 text-emerald-800'
                            : job.status === 'Failed'
                              ? 'bg-red-100 text-red-800'
                              : 'bg-slate-100 text-slate-700'
                        }`}
                      >
                        {job.status}
                      </span>
                    </td>
                    <td className="py-2 px-3 text-xs text-slate-600">
                      {formatIstDateTime(job.createdAt)}
                    </td>
                    <td className="py-2 px-3">
                      {job.status === 'Completed' ? (
                        <button
                          type="button"
                          disabled={downloadMutation.isPending}
                          onClick={() => downloadMutation.mutate(job.id)}
                          className="text-xs font-medium text-indigo-600 hover:text-indigo-700 cursor-pointer"
                        >
                          Download
                        </button>
                      ) : (
                        <span className="text-xs text-slate-400">Waiting...</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </section>
  );
}
