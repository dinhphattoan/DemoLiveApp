import { createBrowserRouter, Navigate, Outlet, useLocation } from 'react-router-dom';
import { Alert, Box, Button, CircularProgress, Typography } from '@mui/material';
import { LoginPage, RegisterPage } from '../auth/pages';
import { hasRole, useAuth } from '../auth/auth';
import { AppShell } from '../components/AppShell';
import { RosterLayout } from '../pages/roster/RosterPage';
import { HistoryPage } from '../pages/history/HistoryPage';
import { ProfilePage } from '../pages/profile/ProfilePage';
import { BalancePage } from '../pages/balance/BalancePage';
import { FinancePage } from '../pages/admin/FinancePage';
import { RulesBooksPage } from '../pages/admin/RulesBooksPage';
import { AccountsPage } from '../pages/admin/AccountsPage';
import { CreateBookingRoute } from '../features/booking-create/CreateBookingRoute';
import { BookingDetailRoute } from '../features/booking-detail/BookingDetailRoute';

function LoadingPage() {
  return <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Checking your account…</Typography></Box>;
}

function SessionError() {
  const { loadError, refresh } = useAuth();
  return (
    <Box className="center-state">
      <Alert severity="error" sx={{ maxWidth: 480 }}>{loadError ?? 'Your session could not be verified.'}</Alert>
      <Button variant="contained" onClick={() => void refresh().catch(() => undefined)}>Try again</Button>
    </Box>
  );
}

function RequireAuth() {
  const { status } = useAuth();
  const location = useLocation();
  if (status === 'loading') return <LoadingPage />;
  if (status === 'error') return <SessionError />;
  if (status === 'anonymous') return <Navigate to="/login" replace state={{ from: `${location.pathname}${location.search}` }} />;
  return <Outlet />;
}

function PublicOnly() {
  const { status, user } = useAuth();
  const location = useLocation();
  if (status === 'loading') return <LoadingPage />;
  if (status === 'error') return <SessionError />;
  if (status === 'authenticated') {
    const state: unknown = location.state;
    const from = typeof state === 'object' && state !== null && 'from' in state && typeof state.from === 'string' && state.from.startsWith('/') ? state.from : '/roster';
    return <Navigate to={hasRole(user, 'Admin') ? '/admin/finance' : from} replace />;
  }
  return <Outlet />;
}

function CommunityOnly() {
  const { user } = useAuth();
  return hasRole(user, 'Community') ? <Outlet /> : <Navigate to="/roster" replace />;
}

function AdminOnly() {
  const { user } = useAuth();
  return hasRole(user, 'Admin') ? <Outlet /> : <Navigate to="/roster" replace />;
}

function NotFoundPage() {
  return (
    <Box className="center-state">
      <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>404 · NOT FOUND</Typography>
      <Typography variant="h2">This page took a wrong turn.</Typography>
      <Button href="/roster" variant="contained">Back to roster</Button>
    </Box>
  );
}

export const router = createBrowserRouter([
  {
    element: <PublicOnly />,
    children: [
      { path: '/login', element: <LoginPage /> },
      { path: '/register', element: <RegisterPage /> },
    ],
  },
  {
    element: <RequireAuth />,
    children: [
      {
        element: <AppShell />,
        children: [
          { path: '/', element: <Navigate to="/roster" replace /> },
          {
            path: '/roster',
            element: <RosterLayout />,
            children: [
              { path: 'bookings/:bookingId', element: <BookingDetailRoute /> },
              {
                element: <CommunityOnly />,
                children: [{ path: 'new', element: <CreateBookingRoute /> }],
              },
            ],
          },
          {
            element: <CommunityOnly />,
            children: [
              { path: '/balance', element: <BalancePage /> },
            ],
          },
          { path: '/history', element: <HistoryPage /> },
          { path: '/profile', element: <ProfilePage /> },
          {
            element: <AdminOnly />,
            children: [
              { path: '/admin/finance', element: <FinancePage /> },
              { path: '/admin/rules', element: <RulesBooksPage /> },
              { path: '/admin/accounts', element: <AccountsPage /> },
            ],
          },
        ],
      },
    ],
  },
  { path: '*', element: <NotFoundPage /> },
]);
