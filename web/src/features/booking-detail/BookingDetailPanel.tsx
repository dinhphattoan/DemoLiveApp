import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { useLocation, useNavigate, useParams } from 'react-router-dom';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  Checkbox,
  Chip,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControl,
  FormControlLabel,
  FormLabel,
  IconButton,
  MenuItem,
  Radio,
  RadioGroup,
  Select,
  Stack,
  TextField,
  Tooltip,
  Typography,
} from '@mui/material';
import { CloseRounded, EditOutlined, EventBusyOutlined } from '@mui/icons-material';
import { ApiError, api } from '../../api/client';
import { hasRole, useAuth } from '../../auth/auth';
import { ConflictModal } from '../../components/ConflictModal';
import { SlidePanel } from '../../components/SlidePanel';
import { validateRule, type ScheduleRule, type ValidationError } from '../../domain/engine';
import { errorsByField } from '../booking-create/validation';
import { cancellableDates, chargedUpcomingCount, scheduleSummary } from './helpers';
import type { BookingDetail, EditResult, BookingOccurrence, ScheduleInterval } from './types';

type EditMode = 'time' | 'schedule' | null;
type Mutation = 'time' | 'schedule' | 'cancel-date' | 'cancel';

function localTime(value: string): string {
  return value.slice(0, 5);
}

function timeForApi(value: string): string {
  return `${value}:00`;
}

function OccurrenceRow({ occurrence, timeZoneId }: { occurrence: BookingOccurrence; timeZoneId: string }) {
  const statusColor = occurrence.state === 'InProgress' ? 'warning' : occurrence.state === 'Returned' ? 'default' : 'success';
  return (
    <Box className="detail-occurrence">
      <Box sx={{ minWidth: 0 }}>
        <Typography variant="body2" sx={{ fontWeight: 700 }}>{occurrence.date}</Typography>
        <Typography variant="caption" color="text.secondary">
          {localTime(occurrence.startTime)}–{localTime(occurrence.endTime)}
        </Typography>
      </Box>
      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center' }}>
        {occurrence.charged && <Chip size="small" label="Charged" color="warning" />}
        <Chip size="small" label={occurrence.state === 'InProgress' ? 'In progress' : occurrence.state} color={statusColor} />
      </Stack>
      <Typography variant="caption" color="text.secondary" className="detail-deadline">
        Deadline {new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short', timeZone: timeZoneId }).format(new Date(occurrence.deadlineUtc))}
      </Typography>
    </Box>
  );
}

export function BookingDetailPanel() {
  const { user } = useAuth();
  const { bookingId } = useParams();
  const location = useLocation();
  const navigate = useNavigate();
  const id = Number(bookingId);
  const [booking, setBooking] = useState<BookingDetail | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [editMode, setEditMode] = useState<EditMode>(null);
  const [editStart, setEditStart] = useState('');
  const [editEnd, setEditEnd] = useState('');
  const [scheduleDraft, setScheduleDraft] = useState<ScheduleRule | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [retryMutation, setRetryMutation] = useState<Mutation | null>(null);
  const [conflict, setConflict] = useState<{ variant: 'clash' | 'deadline'; conflicts?: ApiError['conflicts']; dates?: ApiError['dates'] } | null>(null);
  const [cancelDate, setCancelDate] = useState('');
  const [cancelDateDialog, setCancelDateDialog] = useState(false);
  const [cancelDateConfirm, setCancelDateConfirm] = useState(false);
  const [cancelWholeDialog, setCancelWholeDialog] = useState(false);
  const [editConfirm, setEditConfirm] = useState<Mutation | null>(null);
  const [result, setResult] = useState<EditResult | null>(null);
  const [requestVersion, setRequestVersion] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    if (!Number.isSafeInteger(id) || id < 1) {
      setLoadError('The booking reference is invalid.');
      setLoading(false);
      return () => controller.abort();
    }
    setLoading(true);
    setLoadError(null);
    api.get<BookingDetail>(`/bookings/${id}`, controller.signal)
      .then(setBooking)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) {
          setLoadError(cause instanceof Error ? cause.message : 'Booking details could not be loaded.');
          setBooking(null);
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [id, requestVersion]);

  const chargedSplitCount = useMemo(
    () => chargedUpcomingCount(booking?.outcomes),
    [booking?.outcomes],
  );
  const availableCancelDates = useMemo(
    () => cancellableDates(booking?.nextOccurrences ?? []),
    [booking?.nextOccurrences],
  );
  const selectedCancelOccurrence = availableCancelDates.find((item) => item.date === cancelDate);
  const lateCancel = selectedCancelOccurrence ? Date.now() >= Date.parse(selectedCancelOccurrence.deadlineUtc) : false;
  const localValidation = useMemo((): ValidationError[] => {
    if (!booking || !editMode) return [];
    if (editMode === 'time') {
      return validateRule({ start: editStart, end: editEnd }, booking.schedule);
    }
    if (!scheduleDraft) return [];
    const validation = validateRule({
      start: localTime(booking.startTime),
      end: localTime(booking.endTime),
    }, scheduleDraft);
    if (scheduleDraft.type === 'Recurrence') {
      const periodLength = (Date.parse(`${scheduleDraft.periodEnd}T00:00:00Z`) - Date.parse(`${scheduleDraft.periodStart}T00:00:00Z`)) / 86_400_000;
      if (Number.isFinite(periodLength) && periodLength > 365) {
        validation.push({ code: 'period_too_long', field: 'schedule.periodEnd', message: 'The schedule may span at most 366 inclusive dates.' });
      }
    }
    return validation;
  }, [booking, editMode, editStart, editEnd, scheduleDraft]);
  const localErrors = useMemo(() => errorsByField(localValidation), [localValidation]);
  const errors = { ...localErrors, ...fieldErrors };

  function closePanel() {
    navigate(`/roster${location.search}`);
  }

  function startEdit(mode: Exclude<EditMode, null>) {
    if (!booking) return;
    setFieldErrors({});
    setMessage(null);
    setRetryMutation(null);
    setEditMode(mode);
    if (mode === 'time') {
      setEditStart(localTime(booking.startTime));
      setEditEnd(localTime(booking.endTime));
    } else {
      setScheduleDraft({ ...booking.schedule, weekdays: [...(booking.schedule.weekdays ?? [])] });
    }
  }

  function setScheduleValue(update: Partial<ScheduleRule>) {
    setScheduleDraft((current) => current ? { ...current, ...update } : current);
    setFieldErrors({});
  }

  function scheduleTypeChanged(type: ScheduleRule['type']) {
    if (!scheduleDraft) return;
    if (type === 'SingleDate') {
      setScheduleDraft({ type, periodStart: scheduleDraft.periodStart, periodEnd: scheduleDraft.periodStart });
    } else {
      setScheduleDraft({
        type,
        periodStart: scheduleDraft.periodStart,
        periodEnd: scheduleDraft.periodEnd < scheduleDraft.periodStart ? scheduleDraft.periodStart : scheduleDraft.periodEnd,
        interval: scheduleDraft.interval ?? 'Daily',
        every: scheduleDraft.every ?? 1,
        ...(scheduleDraft.interval === 'Weekly' ? { weekdays: scheduleDraft.weekdays ?? [] } : {}),
        ...(scheduleDraft.interval === 'Monthly' ? { dayOfMonth: scheduleDraft.dayOfMonth ?? 1 } : {}),
      });
    }
    setFieldErrors({});
  }

  function handleMutationError(cause: unknown, mutation: Mutation) {
    if (cause instanceof ApiError) {
      setFieldErrors(Object.fromEntries(Object.entries(cause.errors).map(([field, messages]) => [field, messages.join(', ')])));
      if (cause.code === 'clash') {
        setConflict({ variant: 'clash', conflicts: cause.conflicts });
      } else if (cause.code === 'inside_cancellation_deadline') {
        setConflict({ variant: 'deadline', dates: cause.dates });
      } else if (cause.code === 'lock_timeout' || cause.code === 'deadlock') {
        setRetryMutation(mutation);
        setMessage('The booking is temporarily busy. Nothing was saved; retry when ready.');
      } else if (cause.code === 'date_not_cancellable') {
        setMessage('This occurrence has already started and cannot be cancelled.');
      } else if (cause.code === 'occurrence_charged') {
        setMessage('Charged occurrences cannot be edited.');
      } else {
        setMessage(cause.message);
      }
    } else {
      setMessage(cause instanceof Error ? cause.message : 'The booking change could not be saved.');
    }
  }

  async function sendMutation(mutation: Mutation) {
    if (!booking) return;
    setBusy(true);
    setMessage(null);
    setFieldErrors({});
    setRetryMutation(null);
    try {
      let updated: EditResult;
      if (mutation === 'time') {
        updated = await api.put<EditResult>(`/bookings/${booking.id}/time`, {
          startTime: timeForApi(editStart),
          endTime: timeForApi(editEnd),
        });
      } else if (mutation === 'schedule') {
        updated = await api.put<EditResult>(`/bookings/${booking.id}/schedule`, { schedule: scheduleDraft });
      } else if (mutation === 'cancel-date') {
        updated = await api.post<EditResult>(`/bookings/${booking.id}/cancel-date`, { date: cancelDate });
      } else {
        updated = await api.post<EditResult>(`/bookings/${booking.id}/cancel`);
      }
      setBooking(updated.booking);
      setResult(updated);
      setEditMode(null);
      setEditConfirm(null);
      setCancelDateDialog(false);
      setCancelDateConfirm(false);
      setCancelDate('');
      setCancelWholeDialog(false);
    } catch (cause) {
      handleMutationError(cause, mutation);
    } finally {
      setBusy(false);
    }
  }

  function saveEdit(mutation: 'time' | 'schedule') {
    if (localValidation.length) {
      setFieldErrors(errorsByField(localValidation));
      return;
    }
    if (chargedSplitCount > 0) setEditConfirm(mutation);
    else void sendMutation(mutation);
  }

  function cancelDateDialogSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setCancelDateConfirm(true);
  }

  function localDateLabel(value: string): string {
    const date = new Date(`${value}T00:00:00`);
    return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' }).format(date);
  }

  function goToBooking(targetId: number) {
    navigate(`/roster/bookings/${targetId}${location.search}`);
  }

  if (loading) {
    return (
      <SlidePanel open titleId="booking-detail-title" onClose={closePanel}>
        <Box className="panel-header"><Typography id="booking-detail-title" variant="h2">Booking details</Typography></Box>
        <Box className="detail-loading"><CircularProgress /><Typography color="text.secondary">Loading booking…</Typography></Box>
      </SlidePanel>
    );
  }

  if (!booking) {
    return (
      <SlidePanel open titleId="booking-detail-title" onClose={closePanel}>
        <Box className="panel-header"><Typography id="booking-detail-title" variant="h2">Booking details</Typography><IconButton aria-label="Close booking details" onClick={closePanel}><CloseRounded /></IconButton></Box>
        <Box className="panel-body"><Alert severity="error">{loadError ?? 'Booking not found.'}</Alert><Button sx={{ mt: 2 }} onClick={() => setRequestVersion((value) => value + 1)}>Retry</Button></Box>
      </SlidePanel>
    );
  }

  const ownerCanManage = hasRole(user, 'Community') && booking.isMine && booking.status === 'Active';
  const chargedFixed = booking.splitFrom !== null;
  const lateRule = booking.terms?.refundMode === 'RefundOnCancellation'
    ? `${booking.terms.refundPercent}% refund after ${booking.terms.refundCompletionHours} hours.`
    : 'No cancellation refund is available.';

  return (
    <>
      <SlidePanel open titleId="booking-detail-title" onClose={closePanel}>
        <Box className="panel-header">
          <Box>
            <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>BOOKING DETAILS</Typography>
            <Typography id="booking-detail-title" variant="h2">{booking.referenceNumber}</Typography>
          </Box>
          <IconButton aria-label="Close booking details" onClick={closePanel}><CloseRounded /></IconButton>
        </Box>
        <Box className="panel-body">
          <Stack spacing={2.2}>
            {loadError && <Alert severity="error">{loadError}</Alert>}
            <Card variant="outlined">
              <CardContent>
                <Stack spacing={1.2}>
                  <Box className="detail-title-row">
                    <Typography variant="h3">{booking.bookTitle}</Typography>
                    <Chip size="small" label={booking.status} color={booking.status === 'Active' ? 'success' : 'default'} />
                  </Box>
                  <Typography color="text.secondary">{booking.libraryName} · {booking.timeZoneId}</Typography>
                  <Typography variant="body2"><strong>Owner</strong> · {booking.owner.name}{booking.isMine ? ' (you)' : ''}</Typography>
                  <Typography variant="body2"><strong>Time</strong> · {localTime(booking.startTime)}–{localTime(booking.endTime)}</Typography>
                  <Typography variant="body2"><strong>Schedule</strong> · {scheduleSummary(booking.schedule)}</Typography>
                  <Typography variant="body2"><strong>Created</strong> · {new Date(booking.createdAt).toLocaleString()}</Typography>
                  {booking.effectiveFrom && <Typography variant="body2"><strong>Effective from</strong> · {new Date(booking.effectiveFrom).toLocaleString()}</Typography>}
                  {booking.cancelledAt && <Typography variant="body2"><strong>Cancelled</strong> · {new Date(booking.cancelledAt).toLocaleString()}</Typography>}
                  {booking.removedDates.length > 0 && <Typography variant="body2"><strong>Removed dates</strong> · {booking.removedDates.join(', ')}</Typography>}
                  {booking.remark && <Typography variant="body2"><strong>Remark</strong> · {booking.remark}</Typography>}
                  {booking.terms && (
                    <Box className="detail-terms">
                      <Typography variant="body2" sx={{ fontWeight: 700 }}>Original terms · version {booking.terms.ruleSetVersion}</Typography>
                      <Typography variant="body2">
                        {booking.occurrencePrice != null ? `${new Intl.NumberFormat(undefined, { style: 'currency', currency: booking.terms.currency }).format(booking.occurrencePrice)} per occurrence · ` : ''}
                        {booking.terms.cancellationDeadlineMinutes / 60}h cancellation deadline · {lateRule}
                      </Typography>
                    </Box>
                  )}
                  {chargedFixed && (
                    <Chip size="small" color="warning" label="Fixed (charged)" sx={{ alignSelf: 'flex-start' }} />
                  )}
                </Stack>
              </CardContent>
            </Card>

            {(booking.splitFrom || booking.splitInto.length > 0) && (
              <Card variant="outlined">
                <CardContent>
                  <Typography variant="h3" sx={{ mb: 1.25 }}>Split history</Typography>
                  <Stack spacing={1}>
                    {booking.splitFrom && (
                      <Button variant="text" onClick={() => goToBooking(booking.splitFrom!.id)} sx={{ justifyContent: 'flex-start' }}>
                        Split from {booking.splitFrom.referenceNumber}
                      </Button>
                    )}
                    {booking.splitInto.map((child) => (
                      <Button key={child.id} variant="text" onClick={() => goToBooking(child.id)} sx={{ justifyContent: 'flex-start' }}>
                        Split into {child.referenceNumber} · {child.date}
                      </Button>
                    ))}
                  </Stack>
                </CardContent>
              </Card>
            )}

            <Card variant="outlined">
              <CardContent>
                <Typography variant="h3" sx={{ mb: 1.2 }}>Upcoming occurrences</Typography>
                {booking.nextOccurrences.length === 0 ? (
                  <Typography color="text.secondary">There are no upcoming or in-progress occurrences.</Typography>
                ) : (
                  <Stack divider={<Box className="detail-row-divider" />}>
                    {booking.nextOccurrences.map((occurrence) => <OccurrenceRow key={occurrence.date} occurrence={occurrence} timeZoneId={booking.timeZoneId} />)}
                  </Stack>
                )}
              </CardContent>
            </Card>

            {ownerCanManage && (
              <Card variant="outlined">
                <CardContent>
                  <Typography variant="h3" sx={{ mb: 1.25 }}>Manage booking</Typography>
                  <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 1 }}>
                    {booking.isEditable ? (
                      <>
                        <Button variant="outlined" startIcon={<EditOutlined />} onClick={() => startEdit('time')}>Edit time</Button>
                        <Button variant="outlined" startIcon={<EditOutlined />} onClick={() => startEdit('schedule')}>Edit schedule</Button>
                      </>
                    ) : chargedFixed ? (
                      <Tooltip title="Charged occurrences can't be edited">
                        <span><Button variant="outlined" startIcon={<EditOutlined />} disabled>Edit</Button></span>
                      </Tooltip>
                    ) : null}
                    <Button variant="outlined" color="error" startIcon={<EventBusyOutlined />} onClick={() => setCancelDateDialog(true)} disabled={availableCancelDates.length === 0}>
                      Cancel one date
                    </Button>
                    <Button variant="text" color="error" onClick={() => setCancelWholeDialog(true)}>Cancel whole booking</Button>
                  </Stack>
                  {availableCancelDates.length === 0 && <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>Only dates that have not started can be cancelled individually.</Typography>}
                  {!booking.isEditable && !chargedFixed && <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>This booking is read-only.</Typography>}
                </CardContent>
              </Card>
            )}

            {!booking.isMine && <Alert severity="info">This booking belongs to another member. Details are read-only.</Alert>}
            {booking.isMine && hasRole(user, 'Community') && !ownerCanManage && <Alert severity="info">This booking is read-only because it is {booking.status.toLowerCase()}.</Alert>}
            {!hasRole(user, 'Community') && booking.isMine && <Alert severity="info">Admin accounts have read-only access to bookings.</Alert>}
            {message && (
              <Alert
                severity={retryMutation ? 'warning' : 'error'}
                action={retryMutation ? <Button color="inherit" size="small" disabled={busy} onClick={() => void sendMutation(retryMutation)}>Retry</Button> : undefined}
                onClose={() => setMessage(null)}
              >
                {message}
              </Alert>
            )}
          </Stack>
        </Box>
      </SlidePanel>

      <Dialog open={editMode !== null} onClose={() => !busy && setEditMode(null)} fullWidth maxWidth="sm">
        <DialogTitle>{editMode === 'time' ? 'Edit appointment time' : 'Edit schedule'}</DialogTitle>
        <DialogContent dividers>
          {chargedSplitCount > 0 && (
            <Alert severity="warning" sx={{ mb: 2 }}>
              {chargedSplitCount} charged date{chargedSplitCount === 1 ? '' : 's'} will be split into separate fixed bookings.
            </Alert>
          )}
          {editMode === 'time' && (
            <Stack direction="row" spacing={2} sx={{ pt: 1 }}>
              <TextField label="Start time" type="time" value={editStart} onChange={(event) => { setEditStart(event.target.value); setFieldErrors({}); }} slotProps={{ inputLabel: { shrink: true } }} error={Boolean(errors['time.start'])} helperText={errors['time.start']} fullWidth />
              <TextField label="End time" type="time" value={editEnd} onChange={(event) => { setEditEnd(event.target.value); setFieldErrors({}); }} slotProps={{ inputLabel: { shrink: true } }} error={Boolean(errors['time.end'])} helperText={errors['time.end']} fullWidth />
            </Stack>
          )}
          {editMode === 'schedule' && scheduleDraft && (
            <Stack spacing={2} sx={{ pt: 1 }}>
              <FormControl>
                <FormLabel id="edit-schedule-type">Schedule type</FormLabel>
                <RadioGroup row aria-labelledby="edit-schedule-type" value={scheduleDraft.type} onChange={(event) => scheduleTypeChanged(event.target.value as ScheduleRule['type'])}>
                  <FormControlLabel value="SingleDate" control={<Radio />} label="Single date" />
                  <FormControlLabel value="Recurrence" control={<Radio />} label="Recurring" />
                </RadioGroup>
              </FormControl>
              <Box className="time-fields">
                <TextField label={scheduleDraft.type === 'SingleDate' ? 'Date' : 'Period starts'} type="date" value={scheduleDraft.periodStart} onChange={(event) => setScheduleValue({ periodStart: event.target.value, ...(scheduleDraft.type === 'SingleDate' ? { periodEnd: event.target.value } : {}) })} slotProps={{ inputLabel: { shrink: true } }} error={Boolean(errors[scheduleDraft.type === 'SingleDate' ? 'date' : 'period.start'])} helperText={errors[scheduleDraft.type === 'SingleDate' ? 'date' : 'period.start']} />
                {scheduleDraft.type === 'Recurrence' && <TextField label="Period ends" type="date" value={scheduleDraft.periodEnd} onChange={(event) => setScheduleValue({ periodEnd: event.target.value })} slotProps={{ inputLabel: { shrink: true } }} error={Boolean(errors['period.end'])} helperText={errors['period.end']} />}
              </Box>
              {scheduleDraft.type === 'Recurrence' && (
                <>
                  <FormControl>
                    <FormLabel id="edit-interval">Repeat</FormLabel>
                    <RadioGroup row aria-labelledby="edit-interval" value={scheduleDraft.interval ?? 'Daily'} onChange={(event) => setScheduleValue({ interval: event.target.value as ScheduleInterval, weekdays: event.target.value === 'Weekly' ? scheduleDraft.weekdays ?? [] : scheduleDraft.weekdays, dayOfMonth: event.target.value === 'Monthly' ? scheduleDraft.dayOfMonth ?? 1 : scheduleDraft.dayOfMonth })}>
                      <FormControlLabel value="Daily" control={<Radio />} label="Daily" />
                      <FormControlLabel value="Weekly" control={<Radio />} label="Weekly" />
                      <FormControlLabel value="Monthly" control={<Radio />} label="Monthly" />
                    </RadioGroup>
                  </FormControl>
                  <TextField label="Every" type="number" value={scheduleDraft.every ?? ''} onChange={(event) => setScheduleValue({ every: event.target.value === '' ? null : Number(event.target.value) })} slotProps={{ htmlInput: { min: 1, step: 1 } }} error={Boolean(errors['schedule.every'])} helperText={errors['schedule.every']} />
                  {scheduleDraft.interval === 'Weekly' && (
                    <FormControl error={Boolean(errors['schedule.weekdays'])}>
                      <FormLabel id="edit-weekdays-label">On these weekdays</FormLabel>
                      <Stack direction="row" sx={{ flexWrap: 'wrap' }}>
                        {[
                          [1, 'Mon'], [2, 'Tue'], [3, 'Wed'], [4, 'Thu'], [5, 'Fri'], [6, 'Sat'], [7, 'Sun'],
                        ].map(([day, label]) => {
                          const dayNumber = Number(day);
                          return (
                            <FormControlLabel
                              key={dayNumber}
                              label={String(label)}
                              control={
                                <Checkbox
                                  checked={(scheduleDraft.weekdays ?? []).includes(dayNumber)}
                                  onChange={(event) => setScheduleValue({ weekdays: event.target.checked
                                    ? [...new Set([...(scheduleDraft.weekdays ?? []), dayNumber] as number[])].sort((a, b) => a - b)
                                    : (scheduleDraft.weekdays ?? []).filter((value) => value !== dayNumber) })}
                                />
                              }
                            />
                          );
                        })}
                      </Stack>
                      {errors['schedule.weekdays'] && <Typography variant="caption" color="error">{errors['schedule.weekdays']}</Typography>}
                    </FormControl>
                  )}
                  {scheduleDraft.interval === 'Monthly' && <TextField label="Day of month" type="number" value={scheduleDraft.dayOfMonth ?? ''} onChange={(event) => setScheduleValue({ dayOfMonth: event.target.value === '' ? null : Number(event.target.value) })} slotProps={{ htmlInput: { min: 1, max: 31, step: 1 } }} error={Boolean(errors['schedule.dayOfMonth'])} helperText={errors['schedule.dayOfMonth'] ?? 'Dates that do not exist in a month are skipped.'} />}
                </>
              )}
            </Stack>
          )}
          {Object.keys(errors).length > 0 && <Alert severity="error" sx={{ mt: 2 }}>Correct the highlighted values before saving.</Alert>}
          {message && <Alert severity={retryMutation ? 'warning' : 'error'} sx={{ mt: 2 }} action={retryMutation ? <Button color="inherit" size="small" disabled={busy} onClick={() => void sendMutation(retryMutation)}>Retry</Button> : undefined}>{message}</Alert>}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setEditMode(null)} disabled={busy}>Cancel</Button>
          <Button variant="contained" disabled={busy || localValidation.length > 0} onClick={() => saveEdit(editMode === 'time' ? 'time' : 'schedule')}>
            {busy ? <CircularProgress size={18} color="inherit" /> : 'Save changes'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={editConfirm !== null} onClose={() => !busy && setEditConfirm(null)} fullWidth maxWidth="xs">
        <DialogTitle>Confirm booking change</DialogTitle>
        <DialogContent>
          <Typography>
            {chargedSplitCount} charged date{chargedSplitCount === 1 ? '' : 's'} will be split into separate fixed bookings. The existing booking and reference will be kept.
          </Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setEditConfirm(null)} disabled={busy}>Go back</Button>
          <Button variant="contained" onClick={() => editConfirm && void sendMutation(editConfirm)} disabled={busy}>Continue</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={cancelDateDialog} onClose={() => !busy && setCancelDateDialog(false)} fullWidth maxWidth="xs">
        <Box component="form" onSubmit={cancelDateDialogSubmit}>
          <DialogTitle>Cancel one date</DialogTitle>
          <DialogContent dividers>
            {availableCancelDates.length === 0 ? (
              <Typography color="text.secondary">There are no not-yet-started dates available to cancel.</Typography>
            ) : (
              <Stack spacing={2}>
                <FormControl fullWidth required>
                  <FormLabel id="cancel-date-label">Choose an upcoming date</FormLabel>
                  <Select
                    labelId="cancel-date-label"
                    value={selectedCancelOccurrence ? cancelDate : ''}
                    onChange={(event) => setCancelDate(event.target.value)}
                    displayEmpty
                  >
                    <MenuItem value="" disabled>Select a date</MenuItem>
                    {availableCancelDates.map((occurrence) => (
                      <MenuItem key={occurrence.date} value={occurrence.date}>
                        {localDateLabel(occurrence.date)} · {localTime(occurrence.startTime)}–{localTime(occurrence.endTime)}
                      </MenuItem>
                    ))}
                  </Select>
                </FormControl>
                {lateCancel && selectedCancelOccurrence && (
                  <Alert severity="warning">
                    This date is past its cancellation deadline. The charge will remain; {lateRule}
                  </Alert>
                )}
                {message && <Alert severity="error">{message}</Alert>}
              </Stack>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={() => setCancelDateDialog(false)} disabled={busy}>Back</Button>
            <Button type="submit" variant="contained" color="error" disabled={busy || !cancelDate || availableCancelDates.length === 0}>
              Review cancellation
            </Button>
          </DialogActions>
        </Box>
      </Dialog>

      <Dialog open={cancelDateConfirm} onClose={() => !busy && setCancelDateConfirm(false)} fullWidth maxWidth="xs">
        <DialogTitle>Confirm date cancellation</DialogTitle>
        <DialogContent>
          <Typography>
            Cancel {selectedCancelOccurrence ? localDateLabel(selectedCancelOccurrence.date) : 'this date'} from {booking.referenceNumber}?
          </Typography>
          {lateCancel && <Alert severity="warning" sx={{ mt: 2 }}>The charge will remain; {lateRule}</Alert>}
          {message && <Alert severity={retryMutation ? 'warning' : 'error'} sx={{ mt: 2 }} action={retryMutation ? <Button color="inherit" size="small" disabled={busy} onClick={() => void sendMutation(retryMutation)}>Retry</Button> : undefined}>{message}</Alert>}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCancelDateConfirm(false)} disabled={busy}>Keep date</Button>
          <Button color="error" variant="contained" onClick={() => void sendMutation('cancel-date')} disabled={busy || !selectedCancelOccurrence}>
            {busy ? <CircularProgress size={18} color="inherit" /> : 'Confirm cancellation'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={cancelWholeDialog} onClose={() => !busy && setCancelWholeDialog(false)} fullWidth maxWidth="xs">
        <DialogTitle>Cancel the whole booking?</DialogTitle>
        <DialogContent>
          <Typography>This removes all future dates. Any occurrence already in progress will remain active until it ends.</Typography>
          {message && <Alert severity={retryMutation ? 'warning' : 'error'} sx={{ mt: 2 }} action={retryMutation ? <Button color="inherit" size="small" disabled={busy} onClick={() => void sendMutation(retryMutation)}>Retry</Button> : undefined}>{message}</Alert>}
          {booking.nextOccurrences.some((occurrence) => occurrence.state === 'Upcoming' && Date.now() >= Date.parse(occurrence.deadlineUtc)) && (
            <Alert severity="warning" sx={{ mt: 2 }}>At least one future date is past its cancellation deadline. Charges and refunds follow the original booking terms.</Alert>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCancelWholeDialog(false)} disabled={busy}>Keep booking</Button>
          <Button color="error" variant="contained" onClick={() => void sendMutation('cancel')} disabled={busy}>
            {busy ? <CircularProgress size={18} color="inherit" /> : 'Cancel booking'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={Boolean(result)} onClose={() => setResult(null)} fullWidth maxWidth="sm">
        <DialogTitle>Saved</DialogTitle>
        <DialogContent dividers>
          <Typography color="text.secondary" sx={{ mb: 1.5 }}>{result?.message}</Typography>
          {result?.splitBookings.length ? (
            <>
              <Typography variant="body2" sx={{ mb: 1 }}>New fixed booking references:</Typography>
              {result.splitBookings.map((item) => (
                <Button key={item.id} variant="text" onClick={() => { setResult(null); goToBooking(item.id); }} sx={{ display: 'flex', justifyContent: 'flex-start' }}>
                  {item.referenceNumber} · {item.date}
                </Button>
              ))}
            </>
          ) : null}
        </DialogContent>
        <DialogActions><Button onClick={() => setResult(null)} variant="contained">OK</Button></DialogActions>
      </Dialog>

      <ConflictModal
        open={Boolean(conflict)}
        variant={conflict?.variant ?? 'clash'}
        conflicts={conflict?.conflicts}
        dates={conflict?.dates}
        onClose={() => setConflict(null)}
      />
    </>
  );
}
