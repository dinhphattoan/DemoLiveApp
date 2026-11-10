import { useEffect, useState, type FormEvent, type ReactNode } from 'react';
import { Link as RouterLink, Navigate, useLocation, useNavigate } from 'react-router-dom';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  Divider,
  Link,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import { AutoStoriesRounded, EastRounded, LockOutlined } from '@mui/icons-material';
import { ApiError, api } from '../api/client';
import { hasRole, useAuth, type AuthUser } from './auth';

type DemoAccount = { email: string; password: string; role: string };

function AuthBackdrop() {
  return (
    <Box className="auth-page">
      <Box className="auth-brand" aria-label="LibraryLoop">
        <Box className="brand-mark"><AutoStoriesRounded /></Box>
        <Typography variant="h6" sx={{ fontWeight: 800, letterSpacing: '-0.04em' }}>LibraryLoop</Typography>
      </Box>
      <Box className="auth-intro">
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>A quieter kind of productivity</Typography>
        <Typography variant="h1" sx={{ fontSize: { xs: '2.1rem', md: '3.3rem' }, maxWidth: 520, mt: 1 }}>
          Make room for a good read.
        </Typography>
        <Typography color="text.secondary" sx={{ maxWidth: 490, mt: 2, lineHeight: 1.8 }}>
          Find a library, choose a time that fits, and let the rest of your day take shape around it.
        </Typography>
        <Box className="auth-illustration" aria-hidden="true">
          <div className="book book-one" />
          <div className="book book-two" />
          <div className="book book-three" />
          <div className="plant"><span /><i /><b /></div>
        </Box>
      </Box>
    </Box>
  );
}

function fieldErrors(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError)) return {};
  return Object.fromEntries(Object.entries(error.errors).map(([field, messages]) => [field, messages.join(', ')]));
}

function PageFrame({ children }: { children: ReactNode }) {
  return (
    <Box className="auth-layout">
      <AuthBackdrop />
      <Box className="auth-form-side">{children}</Box>
    </Box>
  );
}

export function LoginPage() {
  const auth = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [accounts, setAccounts] = useState<DemoAccount[]>([]);
  const [demoError, setDemoError] = useState<string | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    api.get<DemoAccount[]>('/auth/demo-accounts', controller.signal)
      .then(setAccounts)
      .catch((cause: unknown) => setDemoError(cause instanceof Error ? cause.message : 'Demo accounts could not be loaded.'));
    return () => controller.abort();
  }, []);

  const nextPath = typeof location.state === 'object' && location.state !== null && 'from' in location.state
    ? String((location.state as { from: string }).from)
    : '/roster';
  if (auth.status === 'authenticated') {
    return <Navigate to={hasRole(auth.user, 'Admin') ? '/admin/finance' : nextPath} replace />;
  }
  const errors = fieldErrors(error);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const user = await api.post<AuthUser>('/auth/login', { email, password });
      await api.refreshAntiforgery();
      await auth.refresh();
      navigate(hasRole(user, 'Admin') ? '/admin/finance' : nextPath, { replace: true });
    } catch (cause) {
      setError(cause);
      if (cause instanceof ApiError && cause.status === 401) setError(new Error('Email or password is incorrect.'));
    } finally {
      setBusy(false);
    }
  }

  return (
    <PageFrame>
      <Card className="auth-card">
        <CardContent sx={{ p: { xs: 3, sm: 4 } }}>
          <Stack spacing={2.5}>
            <Box>
              <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>Welcome back</Typography>
              <Typography variant="h2" sx={{ mt: 0.4 }}>Sign in to your account</Typography>
              <Typography color="text.secondary" sx={{ mt: 1 }}>Your next reading session is waiting.</Typography>
            </Box>
            {error instanceof Error && <Alert severity="error">{error.message}</Alert>}
            <Box component="form" onSubmit={(event) => void submit(event)} noValidate>
              <Stack spacing={2}>
                <TextField
                  label="Email address"
                  type="email"
                  autoComplete="email"
                  required
                  value={email}
                  onChange={(event) => setEmail(event.target.value)}
                  error={Boolean(errors.email)}
                  helperText={errors.email}
                  fullWidth
                />
                <TextField
                  label="Password"
                  type="password"
                  autoComplete="current-password"
                  required
                  value={password}
                  onChange={(event) => setPassword(event.target.value)}
                  error={Boolean(errors.password)}
                  helperText={errors.password}
                  fullWidth
                />
                <Button type="submit" variant="contained" size="large" disabled={busy || !email || !password} endIcon={busy ? <CircularProgress size={18} color="inherit" /> : <EastRounded />}>
                  Sign in
                </Button>
              </Stack>
            </Box>
            <Divider>or use a demo account</Divider>
            {demoError && <Alert severity="warning">Demo account information is unavailable: {demoError}</Alert>}
            {accounts.length > 0 && (
              <Stack spacing={1}>
                {accounts.map((account) => (
                  <Button
                    key={account.email}
                    variant="outlined"
                    color="inherit"
                    startIcon={<LockOutlined />}
                    onClick={() => {
                      setEmail(account.email);
                      setPassword(account.password);
                    }}
                    sx={{ justifyContent: 'space-between', textTransform: 'none' }}
                  >
                    <span>{account.role} · {account.email}</span>
                    <span>Use account</span>
                  </Button>
                ))}
              </Stack>
            )}
            {accounts.length === 0 && !demoError && <Typography variant="body2" color="text.secondary">Demo access is not enabled for this environment.</Typography>}
            <Typography variant="body2" sx={{ textAlign: 'center' }} color="text.secondary">
              New to LibraryLoop? <Link component={RouterLink} to="/register" sx={{ fontWeight: 700 }}>Create an account</Link>
            </Typography>
          </Stack>
        </CardContent>
      </Card>
    </PageFrame>
  );
}

export function RegisterPage() {
  const auth = useAuth();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [dateOfBirth, setDateOfBirth] = useState('');
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  if (auth.status === 'authenticated') {
    return <Navigate to={hasRole(auth.user, 'Admin') ? '/admin/finance' : '/roster'} replace />;
  }
  const errors = fieldErrors(error);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await api.post<AuthUser>('/auth/register', { name, email, password, dateOfBirth, favoriteGenreIds: [] });
      await api.refreshAntiforgery();
      await auth.refresh();
      navigate('/roster', { replace: true });
    } catch (cause) {
      setError(cause);
    } finally {
      setBusy(false);
    }
  }

  return (
    <PageFrame>
      <Card className="auth-card">
        <CardContent sx={{ p: { xs: 3, sm: 4 } }}>
          <Stack spacing={2.5}>
            <Box>
              <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>Start your membership</Typography>
              <Typography variant="h2" sx={{ mt: 0.4 }}>Create an account</Typography>
              <Typography color="text.secondary" sx={{ mt: 1 }}>A few details to make your library visits yours.</Typography>
            </Box>
            {error instanceof ApiError && <Alert severity="error">{error.message}</Alert>}
            {Object.keys(errors).length > 0 && <Alert severity="error">Please review the highlighted information.</Alert>}
            <Box component="form" onSubmit={(event) => void submit(event)} noValidate>
              <Stack spacing={2}>
                <TextField label="Full name" autoComplete="name" required value={name} onChange={(event) => setName(event.target.value)} error={Boolean(errors.name)} helperText={errors.name} />
                <TextField label="Email address" type="email" autoComplete="email" required value={email} onChange={(event) => setEmail(event.target.value)} error={Boolean(errors.email)} helperText={errors.email} />
                <TextField label="Date of birth" type="date" required slotProps={{ inputLabel: { shrink: true } }} value={dateOfBirth} onChange={(event) => setDateOfBirth(event.target.value)} error={Boolean(errors.dateOfBirth)} helperText={errors.dateOfBirth ?? 'Used only to calculate your read-only age.'} />
                <TextField label="Password" type="password" autoComplete="new-password" required value={password} onChange={(event) => setPassword(event.target.value)} error={Boolean(errors.password)} helperText={errors.password ?? 'Choose a password that meets the server security policy.'} />
                <Button type="submit" variant="contained" size="large" disabled={busy || !name || !email || !password || !dateOfBirth} endIcon={busy ? <CircularProgress size={18} color="inherit" /> : <EastRounded />}>
                  Create account
                </Button>
              </Stack>
            </Box>
            <Typography variant="body2" sx={{ textAlign: 'center' }} color="text.secondary">
              Already have an account? <Link component={RouterLink} to="/login" sx={{ fontWeight: 700 }}>Sign in</Link>
            </Typography>
          </Stack>
        </CardContent>
      </Card>
    </PageFrame>
  );
}
