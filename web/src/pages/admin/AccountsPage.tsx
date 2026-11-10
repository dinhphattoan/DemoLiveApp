import { useEffect, useRef, useState } from 'react';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControl,
  MenuItem,
  Select,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import { useAuth } from '../../auth/auth';
import { api, ApiError } from '../../api/client';
import type { AdminAccount, Page } from './types';
import { accountsUrl } from './queries';
import '../../styles.css';

export function AccountsPage() {
  const { user, refresh } = useAuth();
  const [searchInput, setSearchInput] = useState('');
  const [search, setSearch] = useState('');
  const [page, setPage] = useState<Page<AdminAccount> | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [pending, setPending] = useState<{ account: AdminAccount; role: AdminAccount['role'] } | null>(null);
  const [revision, setRevision] = useState(0);
  const generation = useRef(0);
  const moreController = useRef<AbortController | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const requestGeneration = ++generation.current;
    moreController.current?.abort();
    setLoading(true);
    setLoadingMore(false);
    setPage(null);
    setError(null);
    api.get<Page<AdminAccount>>(accountsUrl(search), controller.signal)
      .then((result) => {
        if (requestGeneration === generation.current) setPage(result);
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && requestGeneration === generation.current) setError(cause instanceof Error ? cause.message : 'Accounts could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted && requestGeneration === generation.current) setLoading(false);
      });
    return () => {
      controller.abort();
      moreController.current?.abort();
      generation.current += 1;
    };
  }, [search, revision]);

  async function loadMore() {
    if (page?.nextSkip == null || loadingMore) return;
    const requestGeneration = generation.current;
    const controller = new AbortController();
    moreController.current?.abort();
    moreController.current = controller;
    setLoadingMore(true);
    setError(null);
    try {
      const next = await api.get<Page<AdminAccount>>(accountsUrl(search, page.nextSkip), controller.signal);
      if (requestGeneration !== generation.current) return;
      setPage((current) => current ? { ...next, items: [...current.items, ...next.items] } : next);
    } catch (cause) {
      if (!controller.signal.aborted && requestGeneration === generation.current) setError(cause instanceof Error ? cause.message : 'More accounts could not be loaded.');
    } finally {
      if (requestGeneration === generation.current) setLoadingMore(false);
    }
  }

  async function saveRole() {
    if (!pending) return;
    const target = pending.account;
    setSaving(true);
    setError(null);
    setMessage(null);
    try {
      const saved = await api.put<AdminAccount>(`/admin/accounts/${target.id}/role`, { role: pending.role });
      setPage((current) => current ? { ...current, items: current.items.map((item) => item.id === saved.id ? saved : item) } : current);
      setPending(null);
      setMessage(`${saved.name} now has the ${saved.role} role. Their existing sessions have been revoked.`);
      if (saved.id === user?.id) await refresh().catch(() => null);
    } catch (cause) {
      if (cause instanceof ApiError && cause.code === 'last_admin') {
        setError('The last administrator cannot be demoted.');
      } else {
        setError(cause instanceof Error ? cause.message : 'Role assignment could not be saved.');
      }
    } finally {
      setSaving(false);
    }
  }

  return (
    <Box className="page-width page-content">
      <Stack spacing={0.75} sx={{ mb: 3 }}>
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>ADMINISTRATION</Typography>
        <Typography variant="h1">Accounts</Typography>
        <Typography color="text.secondary">Assign one exclusive role to each account.</Typography>
      </Stack>
      {error && <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>} onClose={() => setError(null)}>{error}</Alert>}
      {message && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setMessage(null)}>{message}</Alert>}
      <Card variant="outlined" className="admin-card">
        <CardContent>
          <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ alignItems: { sm: 'center' }, gap: 1.5, mb: 2 }}>
            <TextField
              label="Search name or email"
              size="small"
              value={searchInput}
              onChange={(event) => setSearchInput(event.target.value)}
              onKeyDown={(event) => { if (event.key === 'Enter') setSearch(searchInput.trim()); }}
              slotProps={{ htmlInput: { maxLength: 100 } }}
              fullWidth
            />
            <Button variant="contained" onClick={() => setSearch(searchInput.trim())}>Search accounts</Button>
          </Stack>
          {loading ? <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading accounts…</Typography></Box> : page?.items.length ? (
            <>
              <Typography variant="body2" color="text.secondary" sx={{ mb: 1.25 }}>Showing {page.items.length} of {page.total} accounts</Typography>
              <Stack divider={<Box className="detail-row-divider" />}>
                {page.items.map((account) => (
                  <Box key={account.id} className="admin-account-row">
                    <Box sx={{ minWidth: 0 }}>
                      <Typography sx={{ fontWeight: 700 }}>{account.name}</Typography>
                      <Typography variant="body2" color="text.secondary">{account.email}</Typography>
                    </Box>
                    <FormControl size="small" sx={{ minWidth: 150 }}>
                      <Select
                        aria-label={`Role for ${account.name}`}
                        value={account.role}
                        onChange={(event) => {
                          const role = event.target.value as AdminAccount['role'];
                          if (role !== account.role) setPending({ account, role });
                        }}
                      >
                        <MenuItem value="Community">Community</MenuItem>
                        <MenuItem value="Admin">Admin</MenuItem>
                      </Select>
                    </FormControl>
                  </Box>
                ))}
              </Stack>
              {page.nextSkip != null && <Stack sx={{ alignItems: 'center', mt: 2 }}><Button variant="outlined" disabled={loadingMore} onClick={() => void loadMore()}>{loadingMore ? <CircularProgress size={18} /> : 'See more accounts'}</Button></Stack>}
            </>
          ) : !loading ? <Typography color="text.secondary">No accounts match your search.</Typography> : null}
        </CardContent>
      </Card>

      <Dialog open={pending !== null} onClose={() => !saving && setPending(null)} fullWidth maxWidth="xs">
        <DialogTitle>Confirm role assignment</DialogTitle>
        <DialogContent>
          {pending && <Typography>
            Change {pending.account.name} from {pending.account.role} to {pending.role}? Role assignment is exclusive and revokes their active sessions.
          </Typography>}
          {pending?.account.role === 'Admin' && pending.role === 'Community' && (
            <Alert severity="warning" sx={{ mt: 2 }}>The server will reject this change if this is the last administrator.</Alert>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPending(null)} disabled={saving}>Cancel</Button>
          <Button variant="contained" onClick={() => void saveRole()} disabled={saving}>{saving ? <CircularProgress size={18} color="inherit" /> : 'Confirm role change'}</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
