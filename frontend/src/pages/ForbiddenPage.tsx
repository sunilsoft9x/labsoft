import { Link } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { getDefaultRoute } from '../auth/permissions';

export function ForbiddenPage() {
  const { me, activeLab } = useAuth();
  const homePath = getDefaultRoute(me, activeLab);

  return (
    <section className="rounded-xl bg-white border border-slate-200 p-6 max-w-lg space-y-3">
      <h1 className="text-xl font-semibold text-slate-900">Access denied</h1>
      <p className="text-sm text-slate-600">
        Your current account or active lab role does not have permission to view this page.
      </p>
      <Link
        to={homePath}
        className="inline-block rounded-lg bg-indigo-600 px-4 py-2 text-sm font-medium text-white hover:bg-indigo-700"
      >
        Go to your home page
      </Link>
    </section>
  );
}
