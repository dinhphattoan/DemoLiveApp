import { useCallback, useEffect, useRef, useState } from 'react';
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
import { useNavigate, useSearchParams } from 'react-router-dom';
import { api } from '../../api/client';
import { scheduleSummary } from '../../features/booking-detail/helpers';
import type { ScheduleRule } from '../../domain/engine';
import type { HistoryStatus } from './query';
import { historyPageUrl, parseHistoryStatus } from './query';
import '../../styles.css';

type BookingSummary = {
  id: number;
  referenceNumber: string;
  bookId: number;
  bookTitle: string;
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  startTime: string;
  endTime: string;
  schedule: ScheduleRule;
  status: 'Active' | 'Cancelled' | 'Returned';
  createdAt: string;
  splitFrom: { id: number; referenceNumber: string } | null;
};

type Page<T> = {
  items: T[];
  total: number;
  skip: number;
  take: number;
  hasMore: boolean;
  nextSkip: number | null;
};

const statusOptions: HistoryStatus[] = ['Active', 'Cancelled', 'Returned', 'All'];

function timeText(value: string): string {
  return value.slice(0, 5);
}

function scheduleText(schedule: ScheduleRule): string {
  return scheduleSummary(schedule);
}

export function HistoryPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const navigate = useNavigate();
  const status = parseHistoryStatus(searchParams.get('status'));
  const [rows, setRows] = useState<BookingSummary[]>([]);
  const [nextSkip, setNextSkip] = useState<number | null>(null);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const requestGeneration = useRef(0);
  const moreController = useRef<AbortController | null>(null);

  useEffect(() => {
    if (searchParams.get('status') !== status) {
      const normalized = new URLSearchParams(searchParams);
      normalized.set('status', status);
      setSearchParams(normalized, { replace: true });
    }
  }, [searchParams, setSearchParams, status]);

  useEffect(() => {
    const controller = new AbortController();
    const generation = ++requestGeneration.current;
    moreController.current?.abort();
    setRows([]);
    setNextSkip(null);
    setTotal(0);
    setLoading(true);
    setLoadingMore(false);
    setError(null);
    api.get<Page<BookingSummary>>(historyPageUrl(status, 0), controller.signal)
      .then((page) => {
        if (generation !== requestGeneration.current) return;
        setRows(page.items);
        setTotal(page.total);
        setNextSkip(page.nextSkip);
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && generation === requestGeneration.current) {
          setError(cause instanceof Error ? cause.message : 'Your booking history could not be loaded.');
        }
      })
      .finally(() => {
        if (!controller.signal.aborted && generation === requestGeneration.current) setLoading(false);
      });
    return () => {
      controller.abort();
      moreController.current?.abort();
    };
  }, [status, revision]);

  const loadMore = useCallback(async () => {
    if (nextSkip === null || loadingMore) return;
    const generation = requestGeneration.current;
    const controller = new AbortController();
    moreController.current?.abort();
    moreController.current = controller;
    setLoadingMore(true);
    setError(null);
    try {
      const page = await api.get<Page<BookingSummary>>(historyPageUrl(status, nextSkip), controller.signal);
      if (generation !== requestGeneration.current) return;
      setRows((current) => [...current, ...page.items]);
      setNextSkip(page.nextSkip);
      setTotal(page.total);
    } catch (cause) {
      if (!controller.signal.aborted && generation === requestGeneration.current) {
        setError(cause instanceof Error ? cause.message : 'The next history page could not be loaded.');
      }
    } finally {
      if (!controller.signal.aborted && generation === requestGeneration.current) setLoadingMore(false);
    }
  }, [loadingMore, nextSkip, status]);

  function changeStatus(value: HistoryStatus) {
    const next = new URLSearchParams(searchParams);
    next.set('status', value);
    setSearchParams(next);
  }

  return (
    <Box className="page-width page-content">
      <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ justifyContent: 'space-between', alignItems: { sm: 'flex-end' }, gap: 2, mb: 3 }}>
        <Box>
          <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>YOUR BOOKINGS</Typography>
          <Typography variant="h1">History</Typography>
          <Typography color="text.secondary">Review your booking rules, visits and split references.</Typography>
        </Box>
        <FormControl size="small" sx={{ minWidth: 190 }}>
          <InputLabel id="history-status-label">Status</InputLabel>
          <Select labelId="history-status-label" label="Status" value={status} onChange={(event) => changeStatus(event.target.value as HistoryStatus)}>
            {statusOptions.map((option) => <MenuItem key={option} value={option}>{option === 'All' ? 'All statuses' : option}</MenuItem>)}
          </Select>
        </FormControl>
      </Stack>

      {error && <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>}>{error}</Alert>}
      {loading ? (
        <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading booking history…</Typography></Box>
      ) : rows.length === 0 ? (
        <Card variant="outlined"><CardContent><Typography variant="h3">No {status === 'All' ? '' : `${status.toLowerCase()} `}bookings yet</Typography><Typography color="text.secondary" sx={{ mt: 0.75 }}>Your booking history will appear here after you make a reservation.</Typography></CardContent></Card>
      ) : (
        <>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>Showing {rows.length} of {total} booking rules</Typography>
          <Stack spacing={1.5}>
            {rows.map((booking) => (
              <Card key={booking.id} variant="outlined">
                <CardContent>
                  <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ justifyContent: 'space-between', alignItems: { sm: 'flex-start' }, gap: 1.5 }}>
                    <Box sx={{ minWidth: 0 }}>
                      <Stack direction="row" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 1 }}>
                        <Typography variant="h3">{booking.bookTitle}</Typography>
                        <Chip size="small" label={booking.status} color={booking.status === 'Active' ? 'success' : 'default'} />
                      </Stack>
                      <Typography variant="body2" color="text.secondary" sx={{ mt: 0.75 }}>
                        {booking.referenceNumber} · {booking.libraryName} · {booking.timeZoneId}
                      </Typography>
                      <Typography variant="body2" sx={{ mt: 0.6 }}>
                        {timeText(booking.startTime)}–{timeText(booking.endTime)} · {scheduleText(booking.schedule)}
                      </Typography>
                      <Typography variant="caption" color="text.secondary">Created {new Date(booking.createdAt).toLocaleDateString()}</Typography>
                      {booking.splitFrom && (
                        <Typography variant="caption" sx={{ display: 'block' }} color="text.secondary">
                          Split from {booking.splitFrom.referenceNumber}
                        </Typography>
                      )}
                    </Box>
                    <Button variant="outlined" onClick={() => navigate(`/roster/bookings/${booking.id}`)}>View details</Button>
                  </Stack>
                </CardContent>
              </Card>
            ))}
          </Stack>
          {nextSkip !== null && (
            <Stack sx={{ alignItems: 'center', mt: 2.5 }}>
              <Button variant="outlined" onClick={() => void loadMore()} disabled={loadingMore}>
                {loadingMore ? <CircularProgress size={18} /> : 'See more'}
              </Button>
            </Stack>
          )}
        </>
      )}
    </Box>
  );
}
