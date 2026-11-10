import { useEffect, useRef, useState } from 'react';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  FormControl,
  InputLabel,
  MenuItem,
  Select,
  Stack,
  Typography,
} from '@mui/material';
import { api } from '../../api/client';
import type { Finance, LedgerEntry, Page } from './types';
import type { TransactionFilter } from './queries';
import { transactionsUrl } from './queries';
import '../../styles.css';

function money(value: number, currency = 'USD'): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value);
}

function dateTime(value: string): string {
  return new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

const kindOptions: TransactionFilter[] = ['All', 'InitialGrant', 'Charge', 'RefundCompleted'];

export function FinancePage() {
  const [finance, setFinance] = useState<Finance | null>(null);
  const [page, setPage] = useState<Page<LedgerEntry> | null>(null);
  const [kind, setKind] = useState<TransactionFilter>('All');
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);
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
    Promise.all([
      api.get<Finance>('/admin/finance', controller.signal),
      api.get<Page<LedgerEntry>>(transactionsUrl(kind), controller.signal),
    ])
      .then(([totals, transactions]) => {
        if (requestGeneration !== generation.current) return;
        setFinance(totals);
        setPage(transactions);
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && requestGeneration === generation.current) setError(cause instanceof Error ? cause.message : 'Finance data could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted && requestGeneration === generation.current) setLoading(false);
      });
    return () => {
      controller.abort();
      moreController.current?.abort();
      generation.current += 1;
    };
  }, [kind, revision]);

  async function loadMore() {
    if (page?.nextSkip == null || loadingMore) return;
    const requestGeneration = generation.current;
    const controller = new AbortController();
    moreController.current?.abort();
    moreController.current = controller;
    setLoadingMore(true);
    setError(null);
    try {
      const next = await api.get<Page<LedgerEntry>>(transactionsUrl(kind, page.nextSkip), controller.signal);
      if (requestGeneration !== generation.current) return;
      setPage((current) => current ? { ...next, items: [...current.items, ...next.items] } : next);
    } catch (cause) {
      if (!controller.signal.aborted && requestGeneration === generation.current) setError(cause instanceof Error ? cause.message : 'More transactions could not be loaded.');
    } finally {
      if (requestGeneration === generation.current) setLoadingMore(false);
    }
  }

  if (loading) return <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading finance…</Typography></Box>;

  return (
    <Box className="page-width page-content">
      <Stack spacing={0.75} sx={{ mb: 3 }}>
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>ADMINISTRATION</Typography>
        <Typography variant="h1">Finance</Typography>
        <Typography color="text.secondary">Charges and completed refunds from the immutable ledger.</Typography>
      </Stack>
      {error && <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>}>{error}</Alert>}
      {finance && (
        <Box className="finance-metrics">
          <Card variant="outlined"><CardContent><Typography variant="caption" color="text.secondary">TOTAL CHARGES</Typography><Typography variant="h2">{money(finance.totalCharges)}</Typography></CardContent></Card>
          <Card variant="outlined"><CardContent><Typography variant="caption" color="text.secondary">COMPLETED REFUNDS</Typography><Typography variant="h2">{money(finance.totalCompletedRefunds)}</Typography></CardContent></Card>
          <Card variant="outlined" className="finance-net"><CardContent><Typography variant="caption" color="text.secondary">NET</Typography><Typography variant="h2">{money(finance.net)}</Typography></CardContent></Card>
        </Box>
      )}

      <Card variant="outlined" className="admin-card">
        <CardContent>
          <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ justifyContent: 'space-between', alignItems: { sm: 'center' }, gap: 1.5, mb: 1 }}>
            <Box><Typography variant="h2">Transactions</Typography><Typography variant="body2" color="text.secondary">Initial grants are listed but excluded from finance totals.</Typography></Box>
            <FormControl size="small" sx={{ minWidth: 200 }}>
              <InputLabel id="transaction-kind-label">Transaction kind</InputLabel>
              <Select labelId="transaction-kind-label" label="Transaction kind" value={kind} onChange={(event) => setKind(event.target.value as TransactionFilter)}>
                {kindOptions.map((option) => <MenuItem key={option} value={option}>{option === 'All' ? 'All kinds' : option}</MenuItem>)}
              </Select>
            </FormControl>
          </Stack>
          {!page?.items.length ? (
            <Typography color="text.secondary" sx={{ py: 2 }}>No ledger transactions match this filter.</Typography>
          ) : (
            <Stack divider={<Box className="detail-row-divider" />}>
              {page.items.map((entry) => (
                <Box key={entry.ledgerId} className="admin-transaction-row">
                  <Box>
                    <Typography sx={{ fontWeight: 700 }}>{entry.description}</Typography>
                    <Typography variant="body2" color="text.secondary">
                      {dateTime(entry.createdAt)}{entry.occurrenceDate ? ` · ${entry.occurrenceDate}` : ''}
                    </Typography>
                  </Box>
                  <Chip size="small" label={entry.kind} variant="outlined" />
                  <Typography sx={{ fontWeight: 700, textAlign: 'right' }}>{money(entry.amount, entry.currency)}</Typography>
                </Box>
              ))}
            </Stack>
          )}
          {page?.nextSkip != null && <Stack sx={{ alignItems: 'center', mt: 2 }}><Button variant="outlined" onClick={() => void loadMore()} disabled={loadingMore}>{loadingMore ? <CircularProgress size={18} /> : 'See more transactions'}</Button></Stack>}
        </CardContent>
      </Card>
    </Box>
  );
}
