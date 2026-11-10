import { useEffect, useRef, useState } from 'react';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControl,
  InputLabel,
  MenuItem,
  Select,
  Stack,
  Typography,
} from '@mui/material';
import { useNavigate } from 'react-router-dom';
import { api } from '../../api/client';
import type { Balance, Charge, Page, Refund, RefundDetail, RefundFilter, RefundOrder } from './types';
import { chargesUrl, refundDetailUrl, refundsUrl } from './queries';
import '../../styles.css';

function money(value: number, currency: string): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value);
}

function when(value: string): string {
  return new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

function localDate(value: string): string {
  return new Date(`${value}T00:00:00`).toLocaleDateString(undefined, { dateStyle: 'medium' });
}

function SectionHeader({ title, count, onSeeMore }: { title: string; count: string; onSeeMore: () => void }) {
  return (
    <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
      <Box>
        <Typography variant="h2">{title}</Typography>
        <Typography variant="body2" color="text.secondary">{count}</Typography>
      </Box>
      <Button onClick={onSeeMore}>See more</Button>
    </Stack>
  );
}

function ChargeRow({ charge, currency, onOpen }: { charge: Charge; currency: string; onOpen: () => void }) {
  return (
    <Box className="balance-row">
      <Box>
        <Typography sx={{ fontWeight: 700 }}>{money(charge.amount, currency)}</Typography>
        <Typography variant="body2" color="text.secondary">{charge.referenceNumber} · {localDate(charge.occurrenceDate)}</Typography>
      </Box>
      <Typography variant="caption" color="text.secondary">{when(charge.createdAt)}</Typography>
      <Button size="small" onClick={onOpen}>View booking</Button>
    </Box>
  );
}

function RefundRow({ refund, currency, onOpen }: { refund: Refund; currency: string; onOpen: () => void }) {
  return (
    <Box className="balance-row">
      <Box>
        <Typography sx={{ fontWeight: 700 }}>{money(refund.amount, currency)} refund · {refund.referenceNumber}</Typography>
        <Typography variant="body2" color="text.secondary">{localDate(refund.occurrenceDate)} · {refund.percent}% of {money(refund.chargeAmount, currency)}</Typography>
      </Box>
      <Chip size="small" label={refund.status === 'InProgress' ? `Completes ${when(refund.completesAt)}` : 'Completed'} color={refund.status === 'InProgress' ? 'warning' : 'success'} />
      <Button size="small" onClick={onOpen}>Details</Button>
    </Box>
  );
}

export function BalancePage() {
  const navigate = useNavigate();
  const [balance, setBalance] = useState<Balance | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const [chargesOpen, setChargesOpen] = useState(false);
  const [chargePage, setChargePage] = useState<Page<Charge> | null>(null);
  const [chargeLoading, setChargeLoading] = useState(false);
  const [chargeError, setChargeError] = useState<string | null>(null);
  const [refundsOpen, setRefundsOpen] = useState(false);
  const [refundPage, setRefundPage] = useState<Page<Refund> | null>(null);
  const [refundStatus, setRefundStatus] = useState<RefundFilter>('InProgress');
  const [refundOrder, setRefundOrder] = useState<RefundOrder>('completesAsc');
  const [refundLoading, setRefundLoading] = useState(false);
  const [refundError, setRefundError] = useState<string | null>(null);
  const [detail, setDetail] = useState<RefundDetail | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<string | null>(null);
  const chargeGeneration = useRef(0);
  const refundGeneration = useRef(0);
  const detailRequest = useRef<AbortController | null>(null);
  const chargeMoreController = useRef<AbortController | null>(null);
  const moreRefundController = useRef<AbortController | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setLoadError(null);
    api.get<Balance>('/balance', controller.signal)
      .then(setBalance)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setLoadError(cause instanceof Error ? cause.message : 'Balance could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [revision]);

  useEffect(() => {
    const generation = ++chargeGeneration.current;
    if (!chargesOpen) return;
    const controller = new AbortController();
    setChargePage(null);
    setChargeLoading(true);
    setChargeError(null);
    api.get<Page<Charge>>(chargesUrl(), controller.signal)
      .then(setChargePage)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && generation === chargeGeneration.current) {
          setChargeError(cause instanceof Error ? cause.message : 'Charges could not be loaded.');
        }
      })
      .finally(() => {
        if (!controller.signal.aborted && generation === chargeGeneration.current) setChargeLoading(false);
      });
    return () => {
      controller.abort();
      chargeMoreController.current?.abort();
      chargeGeneration.current += 1;
    };
  }, [chargesOpen]);

  useEffect(() => {
    const generation = ++refundGeneration.current;
    moreRefundController.current?.abort();
    if (!refundsOpen) return;
    const controller = new AbortController();
    setRefundPage(null);
    setRefundLoading(true);
    setRefundError(null);
    api.get<Page<Refund>>(refundsUrl(refundStatus, refundOrder), controller.signal)
      .then(setRefundPage)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && generation === refundGeneration.current) setRefundError(cause instanceof Error ? cause.message : 'Refunds could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted && generation === refundGeneration.current) setRefundLoading(false);
      });
    return () => {
      controller.abort();
      moreRefundController.current?.abort();
      refundGeneration.current += 1;
    };
  }, [refundsOpen, refundStatus, refundOrder]);

  function openCharges() {
    setChargesOpen(true);
  }

  async function loadMoreCharges() {
    if (chargePage?.nextSkip == null || chargeLoading) return;
    const generation = chargeGeneration.current;
    const controller = new AbortController();
    chargeMoreController.current?.abort();
    chargeMoreController.current = controller;
    setChargeLoading(true);
    setChargeError(null);
    try {
      const page = await api.get<Page<Charge>>(chargesUrl(chargePage.nextSkip), controller.signal);
      if (generation !== chargeGeneration.current) return;
      setChargePage((current) => current ? { ...page, items: [...current.items, ...page.items] } : page);
    } catch (cause) {
      if (!controller.signal.aborted && generation === chargeGeneration.current) setChargeError(cause instanceof Error ? cause.message : 'More charges could not be loaded.');
    } finally {
      if (generation === chargeGeneration.current) setChargeLoading(false);
    }
  }

  async function loadMoreRefunds() {
    if (refundPage?.nextSkip == null || refundLoading) return;
    const generation = refundGeneration.current;
    const controller = new AbortController();
    moreRefundController.current?.abort();
    moreRefundController.current = controller;
    setRefundLoading(true);
    setRefundError(null);
    try {
      const page = await api.get<Page<Refund>>(refundsUrl(refundStatus, refundOrder, refundPage.nextSkip), controller.signal);
      if (generation !== refundGeneration.current) return;
      setRefundPage((current) => current ? { ...page, items: [...current.items, ...page.items] } : page);
    } catch (cause) {
      if (!controller.signal.aborted && generation === refundGeneration.current) setRefundError(cause instanceof Error ? cause.message : 'More refunds could not be loaded.');
    } finally {
      if (generation === refundGeneration.current) setRefundLoading(false);
    }
  }

  async function openRefund(refund: Refund) {
    detailRequest.current?.abort();
    const controller = new AbortController();
    detailRequest.current = controller;
    setDetail(null);
    setDetailError(null);
    setDetailLoading(true);
    try {
      const result = await api.get<RefundDetail>(refundDetailUrl(refund.bookingId, refund.occurrenceDate), controller.signal);
      if (!controller.signal.aborted) setDetail(result);
    } catch (cause) {
      if (!controller.signal.aborted) setDetailError(cause instanceof Error ? cause.message : 'Refund details could not be loaded.');
    } finally {
      if (!controller.signal.aborted) setDetailLoading(false);
    }
  }

  function closeRefundDetail() {
    detailRequest.current?.abort();
    setDetail(null);
    setDetailError(null);
    setDetailLoading(false);
  }

  if (loading) {
    return <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading your balance…</Typography></Box>;
  }

  return (
    <Box className="page-width page-content">
      <Stack spacing={0.75} sx={{ mb: 3 }}>
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>ACCOUNT</Typography>
        <Typography variant="h1">Balance</Typography>
        <Typography color="text.secondary">Charges and refunds are recorded automatically with your bookings.</Typography>
      </Stack>
      {loadError && <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>}>{loadError}</Alert>}
      {balance && (
        <Stack spacing={2}>
          <Card variant="outlined" className="balance-overview">
            <CardContent>
              <Typography variant="overline" color="text.secondary">AVAILABLE BALANCE</Typography>
              <Typography variant="h1">{money(balance.balance, balance.currency)}</Typography>
              <Typography color="text.secondary">Current ledger balance · {balance.chargeCount} charge{balance.chargeCount === 1 ? '' : 's'} · {balance.refundInProgressCount} refund{balance.refundInProgressCount === 1 ? '' : 's'} in progress</Typography>
            </CardContent>
          </Card>

          <Card variant="outlined" className="balance-section">
            <CardContent>
              <SectionHeader title="Charges" count={`${balance.chargeCount} total`} onSeeMore={() => void openCharges()} />
              {balance.recentCharges.length ? (
                <Stack divider={<Box className="detail-row-divider" />} sx={{ mt: 1.5 }}>
                  {balance.recentCharges.map((charge) => (
                    <ChargeRow key={charge.ledgerId} charge={charge} currency={balance.currency} onOpen={() => navigate(`/roster/bookings/${charge.currentBookingId}`)} />
                  ))}
                </Stack>
              ) : <Typography color="text.secondary" sx={{ mt: 1.5 }}>No charges have been recorded.</Typography>}
            </CardContent>
          </Card>

          <Card variant="outlined" className="balance-section">
            <CardContent>
              <SectionHeader title="Refunds in progress" count={`${balance.refundInProgressCount} pending`} onSeeMore={() => { setRefundStatus('InProgress'); setRefundsOpen(true); }} />
              {balance.refundsInProgress.length ? (
                <Stack divider={<Box className="detail-row-divider" />} sx={{ mt: 1.5 }}>
                  {balance.refundsInProgress.map((refund) => (
                    <RefundRow key={`${refund.bookingId}:${refund.occurrenceDate}`} refund={refund} currency={balance.currency} onOpen={() => void openRefund(refund)} />
                  ))}
                </Stack>
              ) : <Typography color="text.secondary" sx={{ mt: 1.5 }}>There are no refunds awaiting completion.</Typography>}
            </CardContent>
          </Card>
        </Stack>
      )}

      <Dialog open={chargesOpen} onClose={() => setChargesOpen(false)} fullWidth maxWidth="md" aria-labelledby="charges-dialog-title">
        <DialogTitle id="charges-dialog-title">All charges</DialogTitle>
        <DialogContent dividers>
          {chargeError && <Alert severity="error" sx={{ mb: 1 }}>{chargeError}</Alert>}
          {chargeLoading && !chargePage ? <CircularProgress /> : chargePage?.items.length ? (
            <Stack divider={<Box className="detail-row-divider" />}>
              {chargePage.items.map((charge) => <ChargeRow key={charge.ledgerId} charge={charge} currency={balance?.currency ?? 'USD'} onOpen={() => navigate(`/roster/bookings/${charge.currentBookingId}`)} />)}
            </Stack>
          ) : !chargeLoading ? <Typography color="text.secondary">No charges found.</Typography> : null}
          {chargePage?.nextSkip != null && <Button sx={{ mt: 1 }} onClick={() => void loadMoreCharges()} disabled={chargeLoading}>{chargeLoading ? 'Loading…' : 'See more'}</Button>}
        </DialogContent>
        <DialogActions><Button onClick={() => setChargesOpen(false)}>Close</Button></DialogActions>
      </Dialog>

      <Dialog open={refundsOpen} onClose={() => setRefundsOpen(false)} fullWidth maxWidth="md" aria-labelledby="refunds-dialog-title">
        <DialogTitle id="refunds-dialog-title">Refund history</DialogTitle>
        <DialogContent dividers>
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mb: 2 }}>
            <FormControl size="small" sx={{ minWidth: 160 }}>
              <InputLabel id="refund-status-label">Status</InputLabel>
              <Select labelId="refund-status-label" label="Status" value={refundStatus} onChange={(event) => setRefundStatus(event.target.value as RefundFilter)}>
                <MenuItem value="All">All statuses</MenuItem>
                <MenuItem value="InProgress">In progress</MenuItem>
                <MenuItem value="Completed">Completed</MenuItem>
              </Select>
            </FormControl>
            <FormControl size="small" sx={{ minWidth: 220 }}>
              <InputLabel id="refund-order-label">Order</InputLabel>
              <Select labelId="refund-order-label" label="Order" value={refundOrder} onChange={(event) => setRefundOrder(event.target.value as RefundOrder)}>
                <MenuItem value="completesAsc">Completes · soonest</MenuItem>
                <MenuItem value="completesDesc">Completes · latest</MenuItem>
                <MenuItem value="requestedDesc">Requested · newest</MenuItem>
              </Select>
            </FormControl>
          </Stack>
          {refundError && <Alert severity="error" sx={{ mb: 1 }}>{refundError}</Alert>}
          {refundLoading && !refundPage ? <CircularProgress /> : refundPage?.items.length ? (
            <Stack divider={<Box className="detail-row-divider" />}>
              {refundPage.items.map((refund) => <RefundRow key={`${refund.bookingId}:${refund.occurrenceDate}`} refund={refund} currency={balance?.currency ?? 'USD'} onOpen={() => void openRefund(refund)} />)}
            </Stack>
          ) : !refundLoading ? <Typography color="text.secondary">No refunds match this filter.</Typography> : null}
          {refundPage?.nextSkip != null && <Button sx={{ mt: 1 }} onClick={() => void loadMoreRefunds()} disabled={refundLoading}>{refundLoading ? 'Loading…' : 'See more'}</Button>}
        </DialogContent>
        <DialogActions><Button onClick={() => setRefundsOpen(false)}>Close</Button></DialogActions>
      </Dialog>

      <Dialog open={detailLoading || detailError !== null || detail !== null} onClose={closeRefundDetail} fullWidth maxWidth="xs" aria-labelledby="refund-detail-title">
        <DialogTitle id="refund-detail-title">Refund details</DialogTitle>
        <DialogContent dividers>
          {detailLoading && <CircularProgress />}
          {detailError && <Alert severity="error">{detailError}</Alert>}
          {detail && (
            <Stack spacing={1}>
              <Typography variant="h2">{money(detail.amount, balance?.currency ?? 'USD')}</Typography>
              <Typography>{detail.percent}% of {money(detail.chargeAmount, balance?.currency ?? 'USD')}</Typography>
              <Typography>Status · {detail.status === 'InProgress' ? 'In progress' : 'Completed'}</Typography>
              <Typography>Requested · {when(detail.requestedAt)}</Typography>
              <Typography>Completes · {when(detail.completesAt)}</Typography>
              {detail.completedAt && <Typography>Completed · {when(detail.completedAt)}</Typography>}
              <Button variant="text" onClick={() => { const bookingId = detail.booking.id; closeRefundDetail(); navigate(`/roster/bookings/${bookingId}`); }}>
                Booking {detail.booking.referenceNumber}
              </Button>
            </Stack>
          )}
        </DialogContent>
        <DialogActions><Button onClick={closeRefundDetail}>Close</Button></DialogActions>
      </Dialog>
    </Box>
  );
}
