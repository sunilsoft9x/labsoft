import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ChangeEvent, useState } from 'react';
import {
  applyStaffImport,
  applyStudentImport,
  getRegistryImportAccess,
  importProblems,
  previewStaffImport,
  previewStudentImport,
  STAFF_CSV_TEMPLATE,
  STUDENT_CSV_TEMPLATE,
  StaffImportPlan,
  StudentImportMode,
  StudentImportPlan,
  StudentImportRowPreview,
} from '../../api/registryImport';

const MAX_FILE_BYTES = 8 * 1024 * 1024;

type Tab = 'students' | 'staff';

interface LoadedFile {
  name: string;
  text: string;
}

function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : 'Request failed.';
}

function readFileText(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result ?? ''));
    reader.onerror = () => reject(reader.error ?? new Error('Could not read the file.'));
    reader.readAsText(file, 'utf-8');
  });
}

function downloadTemplate(name: string, contents: string) {
  const url = URL.createObjectURL(new Blob([contents], { type: 'text/csv' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  URL.revokeObjectURL(url);
}

function FilePicker({
  id,
  file,
  onFile,
  templateName,
  template,
}: {
  id: string;
  file: LoadedFile | null;
  onFile: (file: LoadedFile | null, error?: string) => void;
  templateName: string;
  template: string;
}) {
  const onChange = async (event: ChangeEvent<HTMLInputElement>) => {
    const picked = event.target.files?.[0];
    if (!picked) {
      onFile(null);
      return;
    }
    if (picked.size > MAX_FILE_BYTES) {
      onFile(null, 'The file is larger than 8 MB. Split it into smaller files.');
      return;
    }
    try {
      onFile({ name: picked.name, text: await readFileText(picked) });
    } catch {
      onFile(null, 'Could not read the file.');
    }
  };

  return (
    <div className="flex flex-wrap items-center gap-3">
      <label htmlFor={id} className="text-sm font-medium text-slate-700">
        CSV file
      </label>
      <input
        id={id}
        type="file"
        accept=".csv,text/csv"
        onChange={(event) => void onChange(event)}
        className="text-sm text-slate-700 file:mr-3 file:rounded-lg file:border-0 file:bg-slate-100 file:px-3 file:py-1.5 file:text-sm file:font-medium"
      />
      {file ? <span className="text-xs text-slate-500">{file.name}</span> : null}
      <button
        type="button"
        onClick={() => downloadTemplate(templateName, template)}
        className="text-sm font-medium text-indigo-700 hover:underline"
      >
        Download template
      </button>
    </div>
  );
}

function Problems({ error }: { error: unknown }) {
  if (!error) {
    return null;
  }
  const problems = importProblems(error);
  if (!problems) {
    return (
      <p className="rounded-lg bg-red-50 p-3 text-sm text-red-700" role="alert">
        {errorMessage(error)}
      </p>
    );
  }
  return (
    <div className="rounded-lg bg-red-50 p-3 text-sm text-red-700" role="alert">
      <p className="font-medium">
        The file has {problems.total} problem{problems.total === 1 ? '' : 's'}. Nothing was changed.
      </p>
      <ul className="mt-2 list-disc space-y-0.5 pl-5">
        {problems.messages.map((message) => (
          <li key={message}>{message}</li>
        ))}
      </ul>
      {problems.total > problems.messages.length ? (
        <p className="mt-1 text-xs">Showing the first {problems.messages.length}.</p>
      ) : null}
    </div>
  );
}

function Stat({ label, value, tone = 'slate' }: { label: string; value: number; tone?: 'slate' | 'amber' }) {
  return (
    <div className={`rounded-lg p-3 ${tone === 'amber' ? 'bg-amber-50' : 'bg-slate-50'}`}>
      <dt className="text-xs text-slate-500">{label}</dt>
      <dd className="text-xl font-semibold text-slate-900">{value}</dd>
    </div>
  );
}

function StudentSample({ title, rows, total }: { title: string; rows: StudentImportRowPreview[]; total: number }) {
  if (total === 0) {
    return null;
  }
  return (
    <div>
      <h3 className="text-sm font-semibold text-slate-800">
        {title} ({total}
        {total > rows.length ? `, first ${rows.length} shown` : ''})
      </h3>
      <table className="mt-1 w-full text-left text-sm">
        <thead className="text-xs text-slate-500">
          <tr>
            <th className="py-1 pr-3 font-medium">Roll no</th>
            <th className="py-1 pr-3 font-medium">Name</th>
            <th className="py-1 pr-3 font-medium">Email</th>
            <th className="py-1 font-medium">Changes</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-slate-100">
          {rows.map((row) => (
            <tr key={row.rollNo}>
              <td className="py-1 pr-3 font-mono text-xs">{row.rollNo}</td>
              <td className="py-1 pr-3">{row.fullName}</td>
              <td className="py-1 pr-3 text-slate-600">{row.email}</td>
              <td className="py-1 text-xs text-slate-500">{row.changedFields.join(', ')}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function StudentImport({ modes }: { modes: StudentImportMode[] }) {
  const queryClient = useQueryClient();
  const [file, setFile] = useState<LoadedFile | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [mode, setMode] = useState<StudentImportMode>(modes[0]);
  const [allowMass, setAllowMass] = useState(false);
  const [done, setDone] = useState<StudentImportPlan | null>(null);

  const preview = useMutation({
    mutationFn: () => previewStudentImport({ csv: file!.text, mode, fileName: file!.name }),
  });
  const apply = useMutation({
    mutationFn: (plan: StudentImportPlan) =>
      applyStudentImport({
        csv: file!.text,
        mode,
        fileName: file!.name,
        expectedDeactivated: plan.deactivated,
        allowMassDeactivation: plan.needsMassDeactivationApproval && allowMass,
      }),
    onSuccess: (result) => {
      setDone(result);
      preview.reset();
      void queryClient.invalidateQueries({ queryKey: ['admin', 'registry-status'] });
    },
  });

  const reset = () => {
    preview.reset();
    apply.reset();
    setDone(null);
    setAllowMass(false);
  };

  const plan = preview.data;
  const canApply = plan && (!plan.needsMassDeactivationApproval || allowMass) && !apply.isPending;

  return (
    <section className="space-y-4 rounded-xl border border-slate-200 bg-white p-5">
      <div>
        <h2 className="text-lg font-semibold text-slate-900">Import students</h2>
        <p className="text-sm text-slate-600">
          Columns: <code>roll_no, email, full_name, program, batch, semester</code>. Roll numbers are 10 digits, emails end in
          @chitkara.edu.in, and semester may be blank. Students are matched by roll number.
        </p>
      </div>

      <FilePicker
        id="student-csv"
        file={file}
        templateName="students-template.csv"
        template={STUDENT_CSV_TEMPLATE}
        onFile={(loaded, error) => {
          setFile(loaded);
          setFileError(error ?? null);
          reset();
        }}
      />
      {fileError ? (
        <p className="text-sm text-red-700" role="alert">
          {fileError}
        </p>
      ) : null}

      {modes.length > 1 ? (
        <fieldset className="space-y-1 text-sm">
          <legend className="font-medium text-slate-700">What should happen to students who are not in the file?</legend>
          <label className="flex items-start gap-2">
            <input
              type="radio"
              name="student-mode"
              checked={mode === 'AddUpdateOnly'}
              onChange={() => {
                setMode('AddUpdateOnly');
                reset();
              }}
            />
            <span>Leave them as they are (add and update only)</span>
          </label>
          <label className="flex items-start gap-2">
            <input
              type="radio"
              name="student-mode"
              checked={mode === 'FullSync'}
              onChange={() => {
                setMode('FullSync');
                reset();
              }}
            />
            <span>Deactivate them: the file is the complete university registry (full sync)</span>
          </label>
        </fieldset>
      ) : (
        <p className="text-sm text-slate-600">
          Your upload adds new students and updates existing ones. It never deactivates anyone.
        </p>
      )}

      <button
        type="button"
        disabled={!file || preview.isPending}
        onClick={() => {
          setDone(null);
          apply.reset();
          preview.mutate();
        }}
        className="rounded-lg bg-slate-900 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"
      >
        {preview.isPending ? 'Checking...' : 'Preview import'}
      </button>

      <Problems error={preview.error} />

      {plan ? (
        <div className="space-y-4 border-t border-slate-100 pt-4">
          <p className="text-sm text-slate-700">
            Preview of <strong>{file?.name}</strong>: {plan.rows} rows. Nothing has been changed yet.
          </p>
          <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Stat label="New students" value={plan.added} />
            <Stat label="Updated" value={plan.updated} />
            <Stat label="Unchanged" value={plan.unchanged} />
            <Stat label="To deactivate" value={plan.deactivated} tone={plan.deactivated > 0 ? 'amber' : 'slate'} />
          </dl>
          <StudentSample title="New students" rows={plan.addedSample} total={plan.added} />
          <StudentSample title="Updated students" rows={plan.updatedSample} total={plan.updated} />
          <StudentSample title="Students to deactivate" rows={plan.deactivatedSample} total={plan.deactivated} />

          {plan.needsMassDeactivationApproval ? (
            <div className="rounded-lg bg-amber-50 p-3 text-sm text-amber-900">
              <p>
                This would deactivate {plan.deactivated} of {plan.activeBefore} active students, which is more than the safe
                limit (10% of active students, or 200). Deactivated students cannot borrow until a later import brings them back.
              </p>
              <label className="mt-2 flex items-center gap-2 font-medium">
                <input type="checkbox" checked={allowMass} onChange={(event) => setAllowMass(event.target.checked)} />
                Allow mass deactivation
              </label>
            </div>
          ) : null}

          <button
            type="button"
            disabled={!canApply}
            onClick={() => apply.mutate(plan)}
            className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"
          >
            {apply.isPending ? 'Importing...' : 'Apply import'}
          </button>
          <Problems error={apply.error} />
        </div>
      ) : null}

      {done ? (
        <p className="rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800" role="status">
          Import applied: {done.added} added, {done.updated} updated, {done.unchanged} unchanged, {done.deactivated} deactivated.
        </p>
      ) : null}
    </section>
  );
}

function StaffImport() {
  const [file, setFile] = useState<LoadedFile | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const [done, setDone] = useState<StaffImportPlan | null>(null);
  const queryClient = useQueryClient();

  const preview = useMutation({ mutationFn: () => previewStaffImport(file!.text, file!.name) });
  const apply = useMutation({
    mutationFn: () => applyStaffImport(file!.text, file!.name),
    onSuccess: (result) => {
      setDone(result);
      preview.reset();
      void queryClient.invalidateQueries({ queryKey: ['admin'] });
    },
  });

  const plan = preview.data;
  return (
    <section className="space-y-4 rounded-xl border border-slate-200 bg-white p-5">
      <div>
        <h2 className="text-lg font-semibold text-slate-900">Import staff</h2>
        <p className="text-sm text-slate-600">
          Columns: <code>email, full_name</code>, and optionally <code>lab_code, role</code> (LabIncharge, LabInstructor or
          LabAttendant). Use one row per lab to give someone roles in several labs. The import only adds: it creates staff,
          updates names and adds lab roles. It never deactivates anyone, changes an existing role or makes anyone a
          SuperAdmin; do those on the Admin screen.
        </p>
      </div>

      <FilePicker
        id="staff-csv"
        file={file}
        templateName="staff-template.csv"
        template={STAFF_CSV_TEMPLATE}
        onFile={(loaded, error) => {
          setFile(loaded);
          setFileError(error ?? null);
          preview.reset();
          apply.reset();
          setDone(null);
        }}
      />
      {fileError ? (
        <p className="text-sm text-red-700" role="alert">
          {fileError}
        </p>
      ) : null}

      <button
        type="button"
        disabled={!file || preview.isPending}
        onClick={() => {
          setDone(null);
          apply.reset();
          preview.mutate();
        }}
        className="rounded-lg bg-slate-900 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"
      >
        {preview.isPending ? 'Checking...' : 'Preview import'}
      </button>
      <Problems error={preview.error} />

      {plan ? (
        <div className="space-y-4 border-t border-slate-100 pt-4">
          <p className="text-sm text-slate-700">
            Preview of <strong>{file?.name}</strong>: {plan.rows} rows. Nothing has been changed yet.
          </p>
          <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <Stat label="New staff" value={plan.staffAdded} />
            <Stat label="Names updated" value={plan.staffUpdated} />
            <Stat label="Lab roles added" value={plan.rolesAdded} />
            <Stat label="Already set" value={plan.staffUnchanged + plan.rolesUnchanged} />
          </dl>
          {plan.sample.length ? (
            <table className="w-full text-left text-sm">
              <thead className="text-xs text-slate-500">
                <tr>
                  <th className="py-1 pr-3 font-medium">Email</th>
                  <th className="py-1 pr-3 font-medium">Name</th>
                  <th className="py-1 font-medium">Change</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {plan.sample.map((row, index) => (
                  <tr key={`${row.email}-${index}`}>
                    <td className="py-1 pr-3 text-slate-600">{row.email}</td>
                    <td className="py-1 pr-3">{row.fullName}</td>
                    <td className="py-1 text-xs text-slate-600">{row.change}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <p className="text-sm text-slate-600">Everything in the file is already set up. There is nothing to change.</p>
          )}
          <button
            type="button"
            disabled={apply.isPending}
            onClick={() => apply.mutate()}
            className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white disabled:opacity-50"
          >
            {apply.isPending ? 'Importing...' : 'Apply import'}
          </button>
          <Problems error={apply.error} />
        </div>
      ) : null}

      {done ? (
        <p className="rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800" role="status">
          Import applied: {done.staffAdded} staff added, {done.staffUpdated} names updated, {done.rolesAdded} lab roles added.
        </p>
      ) : null}
    </section>
  );
}

export function ImportsPage() {
  const accessQuery = useQuery({ queryKey: ['admin', 'imports-access'], queryFn: getRegistryImportAccess });
  const [tab, setTab] = useState<Tab>('students');
  const access = accessQuery.data;

  if (accessQuery.isLoading) {
    return <p className="text-sm text-slate-500">Loading...</p>;
  }
  if (accessQuery.isError || !access) {
    return (
      <p className="text-sm text-red-700" role="alert">
        Could not load import access: {errorMessage(accessQuery.error)}
      </p>
    );
  }
  if (!access.canImportStudents && !access.canImportStaff) {
    return <p className="text-sm text-slate-600">You do not have permission to import CSV files.</p>;
  }

  const tabs: { id: Tab; label: string }[] = [
    ...(access.canImportStudents ? [{ id: 'students' as const, label: 'Students' }] : []),
    ...(access.canImportStaff ? [{ id: 'staff' as const, label: 'Staff' }] : []),
  ];
  const activeTab = tabs.some((t) => t.id === tab) ? tab : tabs[0].id;

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">CSV Import</h1>
        <p className="text-sm text-slate-600">Upload a CSV, check the preview, then apply it.</p>
      </div>
      {tabs.length > 1 ? (
        <div className="flex gap-2" role="tablist">
          {tabs.map((t) => (
            <button
              key={t.id}
              type="button"
              role="tab"
              aria-selected={activeTab === t.id}
              onClick={() => setTab(t.id)}
              className={`rounded-lg px-3 py-1.5 text-sm font-medium ${
                activeTab === t.id ? 'bg-slate-900 text-white' : 'bg-white text-slate-700 border border-slate-200'
              }`}
            >
              {t.label}
            </button>
          ))}
        </div>
      ) : null}
      {activeTab === 'students' ? <StudentImport modes={access.studentModes} /> : <StaffImport />}
    </div>
  );
}
