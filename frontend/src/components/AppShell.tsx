import { ReactNode, useState } from 'react';
import { NavLink, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { getNavigationItems, NavItem } from '../auth/permissions';

const SECTION_LABELS: Record<NavItem['section'], string> = {
  counter: 'Counter',
  operations: 'Lab Operations',
  admin: 'Administration',
  student: 'Student Portal',
};

export function AppShell({ children }: { children: ReactNode }) {
  const { me, activeLab, setActiveLabId, signOut } = useAuth();
  const navigate = useNavigate();
  const [signingOut, setSigningOut] = useState(false);

  if (!me) {
    return null;
  }

  const navItems = getNavigationItems(me, activeLab);
  const sections = (['counter', 'operations', 'admin', 'student'] as const)
    .map((section) => ({
      section,
      label: SECTION_LABELS[section],
      items: navItems.filter((item) => item.section === section),
    }))
    .filter((group) => group.items.length > 0);

  const handleSignOut = async () => {
    setSigningOut(true);
    try {
      await signOut();
      navigate('/login', { replace: true });
    } finally {
      setSigningOut(false);
    }
  };

  return (
    <div className="min-h-screen bg-slate-50 text-slate-900 flex flex-col">
      <header className="bg-white border-b border-slate-200 px-4 sm:px-6 h-16 flex items-center justify-between gap-4">
        <div className="flex items-center gap-3 min-w-0">
          <div className="h-9 w-9 rounded-lg bg-indigo-600 text-white font-bold flex items-center justify-center shrink-0">
            LS
          </div>
          <div className="min-w-0">
            <div className="font-semibold text-slate-900 leading-tight truncate">LabSoft</div>
            <div className="text-xs text-slate-500 truncate">Chitkara University Labs</div>
          </div>
        </div>

        <div className="flex items-center gap-3 sm:gap-4">
          {me.kind === 'staff' && me.labs.length > 0 && (
            <label className="flex items-center gap-2 text-sm">
              <span className="text-slate-500 hidden md:inline">Lab:</span>
              <select
                aria-label="Active lab"
                value={activeLab?.id ?? ''}
                onChange={(e) => setActiveLabId(e.target.value)}
                className="rounded-lg border border-slate-300 bg-white px-2.5 py-1.5 text-sm text-slate-800 focus:outline-none focus:ring-2 focus:ring-indigo-500"
              >
                {me.labs.map((lab) => (
                  <option key={lab.id} value={lab.id}>
                    {lab.name}
                  </option>
                ))}
              </select>
            </label>
          )}

          <div className="hidden sm:flex flex-col items-end text-right">
            <span className="text-sm font-medium text-slate-900 leading-tight">{me.name}</span>
            <span className="text-xs text-slate-500">
              {me.email}
              {me.isSuperAdmin ? ' · SuperAdmin' : me.isAdmin ? ' · Admin' : me.kind === 'student' ? ' · Student' : ''}
            </span>
          </div>

          <button
            type="button"
            onClick={handleSignOut}
            disabled={signingOut}
            className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50 cursor-pointer"
          >
            {signingOut ? 'Signing out...' : 'Sign out'}
          </button>
        </div>
      </header>

      <div className="flex-1 flex flex-col md:flex-row">
        <aside className="w-full md:w-60 bg-white border-b md:border-b-0 md:border-r border-slate-200 p-4 shrink-0">
          <nav aria-label="Main navigation" className="space-y-5">
            {sections.map((group) => (
              <div key={group.section}>
                <div className="px-2.5 mb-1.5 text-xs font-semibold uppercase tracking-wider text-slate-400">
                  {group.label}
                </div>
                <ul className="space-y-1">
                  {group.items.map((item) => (
                    <li key={item.path}>
                      <NavLink
                        to={item.path}
                        end={item.path === '/desk'}
                        className={({ isActive }) =>
                          `block rounded-lg px-2.5 py-2 text-sm font-medium transition-colors ${
                            isActive
                              ? 'bg-indigo-50 text-indigo-700'
                              : 'text-slate-700 hover:bg-slate-100 hover:text-slate-900'
                          }`
                        }
                      >
                        {item.label}
                      </NavLink>
                    </li>
                  ))}
                </ul>
              </div>
            ))}
          </nav>
        </aside>

        <main className="flex-1 p-6 max-w-6xl w-full">{children}</main>
      </div>
    </div>
  );
}
