import { createBrowserRouter, Navigate, Outlet, useLocation } from 'react-router-dom';
import { Alert, Box, Button, CircularProgress, Stack, Typography } from '@mui/material';
import { AdminPanelSettingsOutlined, AutoStoriesRounded } from '@mui/icons-material';
import { LoginPage, RegisterPage } from '../auth/pages';
import { hasRole, useAuth } from '../auth/auth';
import { AppShell } from '../components/AppShell';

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
  const { status } = useAuth();
  if (status === 'loading') return <LoadingPage />;
  if (status === 'error') return <SessionError />;
  if (status === 'authenticated') return <Navigate to="/roster" replace />;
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

function FeaturePage({ title, description, admin = false }: { title: string; description: string; admin?: boolean }) {
  return (
    <Stack spacing={2} className="feature-placeholder">
      <Box className="feature-icon">{admin ? <AdminPanelSettingsOutlined /> : <AutoStoriesRounded />}</Box>
      <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>{admin ? 'ADMINISTRATION' : 'LIBRARYLOOP'}</Typography>
      <Typography variant="h1">{title}</Typography>
      <Typography color="text.secondary" sx={{ maxWidth: 520 }}>{description}</Typography>
      <Typography variant="body2" color="text.secondary">This workspace is ready for its connected service.</Typography>
    </Stack>
  );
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
          { path: '/roster', element: <FeaturePage title="Library roster" description="Browse book availability across your libraries and reserve the time that works for you." /> },
          {
            element: <CommunityOnly />,
            children: [
              { path: '/roster/new', element: <FeaturePage title="Create a booking" description="Choose one or more books and build a schedule that fits your routine." /> },
              { path: '/balance', element: <FeaturePage title="Your balance" description="Review your available balance, charges and refunds." /> },
            ],
          },
          { path: '/roster/bookings/:bookingId', element: <FeaturePage title="Booking details" description="Review this booking and manage its schedule." /> },
          { path: '/history', element: <FeaturePage title="Booking history" description="Track the status of your bookings and their upcoming visits." /> },
          { path: '/profile', element: <FeaturePage title="Your profile" description="Keep your account and library preferences up to date." /> },
          {
            element: <AdminOnly />,
            children: [
              { path: '/admin/finance', element: <FeaturePage title="Finance" description="Review booking charges, refunds and ledger activity." admin /> },
              { path: '/admin/rules', element: <FeaturePage title="Rules & books" description="Manage booking terms and catalog pricing." admin /> },
              { path: '/admin/accounts', element: <FeaturePage title="Accounts" description="Assign exclusive account roles." admin /> },
            ],
          },
        ],
      },
    ],
  },
  { path: '*', element: <NotFoundPage /> },
]);
