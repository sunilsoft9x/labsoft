import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Outlet, Route, Routes } from 'react-router-dom';
import { AuthProvider, HomeRedirect, RequireAccess, RequireAuth } from './auth/AuthContext';
import { ROUTE_DEFINITIONS } from './auth/permissions';
import { AppShell } from './components/AppShell';
import { DeskPage } from './features/desk/DeskPage';
import { ItemsPage } from './features/items/ItemsPage';
import { ReturnsPage } from './features/returns/ReturnsPage';
import { StoragePage } from './features/storage/StoragePage';
import { StudentPortalPage } from './features/student/StudentPortalPage';
import { ForbiddenPage } from './pages/ForbiddenPage';
import { LoginPage } from './pages/LoginPage';
import { ShellPlaceholderPage } from './pages/PlaceholderPages';

const PAGE_DESCRIPTIONS: Record<string, string> = {
  '/approvals': 'Review Days loan requests, incident write-offs, and purchase order approvals.',
  '/purchase-orders': 'Create purchase requests, track approvals, and record goods receipts.',
  '/stocktake': 'Record shelf audit counts and apply reconciled stocktake adjustments.',
  '/reports': 'Run stock, ledger, defaulter, consumption, and procurement exports.',
  '/settings/lab': 'Configure lab loan limits, open hours, and staff permission overrides.',
  '/department': 'Department Head overview across department labs, alerts, and fallback approvals.',
  '/admin': 'Manage departments, labs, courses, staff assignments, and backup status.',
};

function renderRoutePage(path: string, label: string) {
  switch (path) {
    case '/desk':
      return <DeskPage />;
    case '/desk/returns':
      return <ReturnsPage />;
    case '/items':
      return <ItemsPage />;
    case '/storage':
      return <StoragePage />;
    case '/student':
      return <StudentPortalPage />;
    default:
      return (
        <ShellPlaceholderPage
          title={label}
          description={PAGE_DESCRIPTIONS[path] ?? ''}
        />
      );
  }
}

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
                {renderRoutePage(route.path, route.label)}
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
