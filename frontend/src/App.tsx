import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Outlet, Route, Routes } from 'react-router-dom';
import { AuthProvider, HomeRedirect, RequireAccess, RequireAuth } from './auth/AuthContext';
import { ROUTE_DEFINITIONS } from './auth/permissions';
import { AppShell } from './components/AppShell';
import { ForbiddenPage } from './pages/ForbiddenPage';
import { LoginPage } from './pages/LoginPage';
import { ShellPlaceholderPage } from './pages/PlaceholderPages';

const PAGE_DESCRIPTIONS: Record<string, string> = {
  '/desk': 'Counter desk for scanning student IDs, building issue baskets, and issuing items.',
  '/desk/returns': 'Process item returns, settle consumable quantities, and report incidents.',
  '/approvals': 'Review Days loan requests, incident write-offs, and purchase order approvals.',
  '/items': 'Browse and manage lab inventory items, thresholds, and unit settings.',
  '/storage': 'Browse and manage the Almirah, Shelf, and Box storage location hierarchy.',
  '/purchase-orders': 'Create purchase requests, track approvals, and record goods receipts.',
  '/stocktake': 'Record shelf audit counts and apply reconciled stocktake adjustments.',
  '/reports': 'Run stock, ledger, defaulter, consumption, and procurement exports.',
  '/settings/lab': 'Configure lab loan limits, open hours, and staff permission overrides.',
  '/department': 'Department Head overview across department labs, alerts, and fallback approvals.',
  '/admin': 'Manage departments, labs, courses, staff assignments, and backup status.',
  '/student': 'View active loans, IST due countdowns, holds, receipts, and contact preferences.',
};

function ProtectedShellLayout() {
  return (
    <RequireAuth>
      <AppShell>
        <Outlet />
      </AppShell>
    </RequireAuth>
  );
}

export function AppRoutes() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route element={<ProtectedShellLayout />}>
        <Route path="/" element={<HomeRedirect />} />
        {ROUTE_DEFINITIONS.map((route) => (
          <Route
            key={route.path}
            path={route.path}
            element={
              <RequireAccess rule={route.access}>
                <ShellPlaceholderPage
                  title={route.label}
                  description={PAGE_DESCRIPTIONS[route.path] ?? ''}
                />
              </RequireAccess>
            }
          />
        ))}
        <Route path="/forbidden" element={<ForbiddenPage />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      refetchOnWindowFocus: false,
    },
  },
});

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </BrowserRouter>
    </QueryClientProvider>
  );
}

export default App;
