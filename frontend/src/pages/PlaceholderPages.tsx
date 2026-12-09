import { useAuth } from '../auth/AuthContext';

interface ShellPlaceholderProps {
  title: string;
  description: string;
}

export function ShellPlaceholderPage({ title, description }: ShellPlaceholderProps) {
  const { me, activeLab } = useAuth();

  return (
    <section className="space-y-4">
      <div className="rounded-xl bg-white border border-slate-200 p-6 space-y-2">
        <h1 className="text-xl font-semibold text-slate-900">{title}</h1>
        <p className="text-sm text-slate-600">{description}</p>
      </div>

      <div className="rounded-xl bg-white border border-slate-200 p-5 text-sm text-slate-700 space-y-1">
        <div>
          <span className="font-medium text-slate-900">Signed in as:</span> {me?.name} ({me?.email})
        </div>
        {activeLab && (
          <div>
            <span className="font-medium text-slate-900">Active lab:</span> {activeLab.name}
          </div>
        )}
      </div>
    </section>
  );
}
