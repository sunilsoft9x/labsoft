import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { BrowserRouter, Navigate, Outlet, Route, Routes } from 'react-router-dom';
import { AuthProvider, HomeRedirect, RequireAccess, RequireAuth } from './auth/AuthContext';
import { ROUTE_DEFINITIONS } from './auth/permissions';
import { AppShell } from './components/AppShell';
import { AdminPage } from './features/admin/AdminPage';
import { ApprovalsPage } from './features/approvals/ApprovalsPage';
import { DepartmentDashboardPage } from './features/department/DepartmentDashboardPage';
import { DeskPage } from './features/desk/DeskPage';
import { ImportsPage } from './features/imports/ImportsPage';
import { ItemsPage } from './features/items/ItemsPage';
import { PurchaseOrdersPage } from './features/po/PurchaseOrdersPage';
import { ReportsPage } from './features/reports/ReportsPage';
import { ReturnsPage } from './features/returns/ReturnsPage';
import { LabSettingsPage } from './features/settings/LabSettingsPage';
import { StocktakePage } from './features/stocktake/StocktakePage';
import { StoragePage } from './features/storage/StoragePage';
import { StudentPortalPage } from './features/student/StudentPortalPage';
import { ForbiddenPage } from './pages/ForbiddenPage';
import { LoginPage } from './pages/LoginPage';

function renderRoutePage(path: string) {
  switch (path) {
    case '/desk':
      return <DeskPage />;
    case '/desk/returns':
      return <ReturnsPage />;
    case '/approvals':
      return <ApprovalsPage />;
    case '/items':
      return <ItemsPage />;
    case '/storage':
      return <StoragePage />;
    case '/purchase-orders':
      return <PurchaseOrdersPage />;
    case '/stocktake':
      return <StocktakePage />;
    case '/reports':
      return <ReportsPage />;
    case '/settings/lab':
      return <LabSettingsPage />;
    case '/department':
      return <DepartmentDashboardPage />;
    case '/admin':
      return <AdminPage />;
    case '/imports':
      return <ImportsPage />;
    case '/student':
      return <StudentPortalPage />;
    default:
      return <ForbiddenPage />;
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
                {renderRoutePage(route.path)}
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
