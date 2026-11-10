import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import {
  Alert,
  Autocomplete,
  Box,
  Button,
  Card,
  CardContent,
  Checkbox,
  CircularProgress,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  FormControl,
  FormControlLabel,
  FormGroup,
  FormLabel,
  IconButton,
  Radio,
  RadioGroup,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import { CloseRounded, DoneRounded, SelectAllRounded } from '@mui/icons-material';
import { ApiError, api } from '../../api/client';
import { findConflicts, type AppointmentTime, type ScheduleRule } from '../../domain/engine';
import { ConflictModal } from '../../components/ConflictModal';
import { SlidePanel } from '../../components/SlidePanel';
import type { Branch, Genre, Library } from '../../pages/roster/types';
import { parseRosterFilters } from '../../pages/roster/query';
import { activeRuleToDomain, type ActiveRuleDto, type BookingPreview, type CatalogBook, type CreatedBookings } from './bookingTypes';
import { errorsByField, validateBookingForm } from './validation';

type BookPage = {
  items: CatalogBook[];
  total: number;
  hasMore: boolean;
  nextSkip: number | null;
};

type Scope = 'single' | 'multiple';
type ScheduleKind = 'SingleDate' | 'Recurrence';
type Interval = 'Daily' | 'Weekly' | 'Monthly';
type ConflictState = {
  variant: 'clash' | 'deadline';
  conflicts?: {
    bookId: number;
    bookTitle: string;
    date: string;
    startTime: string;
    endTime: string;
    otherReferenceNumber: string;
    otherUserName: string | null;
  }[];
  dates?: {
    bookId?: number;
    bookTitle?: string;
    date: string;
    startTime?: string;
    endTime?: string;
    deadlineUtc?: string;
  }[];
};

const weekDays = [
  { day: 1, label: 'Mon' },
  { day: 2, label: 'Tue' },
  { day: 3, label: 'Wed' },
  { day: 4, label: 'Thu' },
  { day: 5, label: 'Fri' },
  { day: 6, label: 'Sat' },
  { day: 7, label: 'Sun' },
];

function localDate(date: Date): string {
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

function addDays(date: string, days: number): string {
  const [year, month, day] = date.split('-').map(Number);
  const result = new Date(0);
  result.setFullYear(year!, month! - 1, day! + days);
  return localDate(result);
}

function formatMoney(value: number, currency: string): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value);
}

function fieldMessage(errors: Record<string, string>, field: string): string | undefined {
  return errors[field];
}

function fieldInputProps(errors: Record<string, string>, field: string) {
  const message = fieldMessage(errors, field);
  return { error: Boolean(message), helperText: message };
}

type CandidateFilters = { branches: number[]; libraries: number[]; genres: number[] };

function catalogFilters(filters: CandidateFilters): URLSearchParams {
  const query = new URLSearchParams();
  for (const id of filters.branches) query.append('branchIds', String(id));
  for (const id of filters.libraries) query.append('libraryIds', String(id));
  for (const id of filters.genres) query.append('genreIds', String(id));
  return query;
}

function catalogQuery(filters: CandidateFilters, skip = 0, take = 30): URLSearchParams {
  const query = catalogFilters(filters);
  query.set('skip', String(skip));
  query.set('take', String(take));
  return query;
}

function parseLocalDate(value: string): string {
  return value;
}

export function CreateBookingPanel() {
  const location = useLocation();
  const navigate = useNavigate();
  const rosterFilters = useMemo(() => parseRosterFilters(new URLSearchParams(location.search)), [location.search]);
  const initialDate = useMemo(() => addDays(localDate(new Date()), 1), []);
  const [scope, setScope] = useState<Scope>('single');
  const [singleBookId, setSingleBookId] = useState<number | null>(null);
  const [selectedIds, setSelectedIds] = useState<number[]>([]);
  const [branches, setBranches] = useState<Branch[]>([]);
  const [libraries, setLibraries] = useState<Library[]>([]);
  const [genres, setGenres] = useState<Genre[]>([]);
  const [branchIds, setBranchIds] = useState(rosterFilters.branches);
  const [libraryIds, setLibraryIds] = useState(rosterFilters.libraries);
  const [genreIds, setGenreIds] = useState(rosterFilters.genres);
  const [candidateBooks, setCandidateBooks] = useState<CatalogBook[]>([]);
  const [candidateTotal, setCandidateTotal] = useState(0);
  const [singleBooks, setSingleBooks] = useState<CatalogBook[]>([]);
  const [booksById, setBooksById] = useState<Map<number, CatalogBook>>(new Map());
  const [candidateHasMore, setCandidateHasMore] = useState(false);
  const [candidateLoading, setCandidateLoading] = useState(false);
  const [moreLoading, setMoreLoading] = useState(false);
  const [selectAllLoading, setSelectAllLoading] = useState(false);
  const [referencesLoading, setReferencesLoading] = useState(true);
  const [librariesFetchedAt, setLibrariesFetchedAt] = useState(Date.now());
  const [startTime, setStartTime] = useState('09:00');
  const [endTime, setEndTime] = useState('10:00');
  const [scheduleKind, setScheduleKind] = useState<ScheduleKind>('SingleDate');
  const [singleDate, setSingleDate] = useState(initialDate);
  const [periodStart, setPeriodStart] = useState(initialDate);
  const [periodEnd, setPeriodEnd] = useState(addDays(initialDate, 6));
  const [interval, setInterval] = useState<Interval>('Daily');
  const [every, setEvery] = useState<number | ''>(1);
  const [weekdays, setWeekdays] = useState<number[]>([]);
  const [dayOfMonth, setDayOfMonth] = useState<number | ''>(1);
  const [remark, setRemark] = useState('');
  const [preview, setPreview] = useState<BookingPreview | null>(null);
  const [previewLoading, setPreviewLoading] = useState(false);
  const [refreshPreviewVersion, setRefreshPreviewVersion] = useState(0);
  const [termsAccepted, setTermsAccepted] = useState(false);
  const [serverErrors, setServerErrors] = useState<Record<string, string>>({});
  const [conflict, setConflict] = useState<ConflictState | null>(null);
  const [previewDeadline, setPreviewDeadline] = useState<NonNullable<ConflictState['dates']>>([]);
  const [busy, setBusy] = useState(false);
  const [retryVisible, setRetryVisible] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [success, setSuccess] = useState<CreatedBookings | null>(null);
  const [selectionError, setSelectionError] = useState<string | null>(null);
  const query = useMemo(
    () => catalogQuery({ branches: branchIds, libraries: libraryIds, genres: genreIds }).toString(),
    [branchIds, libraryIds, genreIds],
  );
  const branchLibraries = useMemo(
    () => branchIds.length ? libraries.filter((library) => library.branchIds.some((id) => branchIds.includes(id))) : libraries,
    [branchIds, libraries],
  );
  const selectedBookIds = useMemo(() => scope === 'single'
    ? singleBookId === null ? [] : [singleBookId]
    : selectedIds,
  [scope, singleBookId, selectedIds]);
  const selectedBooks = useMemo(
    () => selectedBookIds.map((id) => booksById.get(id)).filter((book): book is CatalogBook => book !== undefined),
    [booksById, selectedBookIds],
  );
  const schedule = useMemo<ScheduleRule>(() => scheduleKind === 'SingleDate'
    ? { type: 'SingleDate', periodStart: parseLocalDate(singleDate), periodEnd: parseLocalDate(singleDate) }
    : {
        type: 'Recurrence',
        periodStart,
        periodEnd,
        interval,
        every: every === '' ? null : every,
        ...(interval === 'Weekly' ? { weekdays } : {}),
        ...(interval === 'Monthly' ? { dayOfMonth: dayOfMonth === '' ? null : dayOfMonth } : {}),
      },
  [scheduleKind, singleDate, periodStart, periodEnd, interval, every, weekdays, dayOfMonth]);
  const time: AppointmentTime = useMemo(() => ({ start: startTime, end: endTime }), [startTime, endTime]);
  const validationErrors = useMemo(() => referencesLoading ? [] : validateBookingForm({
    start: startTime,
    end: endTime,
    schedule,
    bookIds: selectedBookIds,
    books: selectedBooks,
    libraries,
    fetchedAt: librariesFetchedAt,
  }), [referencesLoading, startTime, endTime, schedule, selectedBookIds, selectedBooks, libraries, librariesFetchedAt]);
  const clientErrors = useMemo(() => errorsByField(validationErrors), [validationErrors]);
  const errors = useMemo(() => ({ ...clientErrors, ...serverErrors }), [clientErrors, serverErrors]);
  const previewPayload = useMemo(() => selectedBookIds.length && validationErrors.length === 0
    ? {
        bookIds: selectedBookIds,
        startTime: `${startTime}:00`,
        endTime: `${endTime}:00`,
        schedule,
        remark: remark.trim() || null,
        acceptedTerms: false,
      }
    : null,
  [selectedBookIds, validationErrors, startTime, endTime, schedule, remark]);
  const previewKey = useMemo(() => previewPayload ? JSON.stringify(previewPayload) : '', [previewPayload]);
  const requestControllers = useRef<Set<AbortController>>(new Set());
  const ownerZones = [...new Set(selectedBooks.map((book) => book.timeZoneId))];

  function clearServerErrors() {
    setServerErrors({});
    setMessage(null);
    setRetryVisible(false);
  }

  useEffect(() => {
    const controller = new AbortController();
    void Promise.all([
      api.get<Branch[]>('/branches', controller.signal),
      api.get<Library[]>('/libraries', controller.signal),
      api.get<Genre[]>('/genres', controller.signal),
    ])
      .then(([branchRows, libraryRows, genreRows]) => {
        setBranches(branchRows);
        setLibraries(libraryRows);
        setGenres(genreRows);
        setLibrariesFetchedAt(Date.now());
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setMessage(cause instanceof Error ? cause.message : 'Reference data could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted) setReferencesLoading(false);
      });

    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    async function loadAllBooks() {
      try {
        const all: CatalogBook[] = [];
        let skip = 0;
        let hasMore = true;
        while (hasMore && !controller.signal.aborted) {
          const page = await api.get<BookPage>(`/books?skip=${skip}&take=100`, controller.signal);
          all.push(...page.items);
          hasMore = page.hasMore;
          skip = page.nextSkip ?? skip + page.items.length;
        }
        if (!controller.signal.aborted) {
          setSingleBooks(all);
          setBooksById((current) => new Map([...current, ...all.map((book) => [book.id, book] as const)]));
        }
      } catch (cause) {
        if (!controller.signal.aborted) setMessage(cause instanceof Error ? cause.message : 'Books could not be loaded.');
      }
    }
    void loadAllBooks();
    return () => controller.abort();
  }, []);

  useEffect(() => {
    if (scope !== 'multiple') return;
    const controller = new AbortController();
    requestControllers.current.add(controller);
    setCandidateLoading(true);
    setSelectionError(null);
    api.get<BookPage>(`/books?${query}`, controller.signal)
      .then((page) => {
        setCandidateBooks(page.items);
        setCandidateTotal(page.total);
        setCandidateHasMore(page.hasMore);
        setBooksById((current) => new Map([...current, ...page.items.map((book) => [book.id, book] as const)]));
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setSelectionError(cause instanceof Error ? cause.message : 'Candidate books could not be loaded.');
      })
      .finally(() => {
        requestControllers.current.delete(controller);
        if (!controller.signal.aborted) setCandidateLoading(false);
      });
    return () => {
      controller.abort();
      requestControllers.current.delete(controller);
    };
  }, [scope, query]);

  useEffect(() => {
    if (!previewPayload || !previewKey || referencesLoading) {
      setPreview(null);
      setPreviewDeadline([]);
      setTermsAccepted(false);
      return;
    }
    const controller = new AbortController();
    requestControllers.current.add(controller);
    const timer = window.setTimeout(() => {
      setPreviewLoading(true);
      api.post<BookingPreview>('/bookings/preview', previewPayload, controller.signal)
        .then((result) => {
          setPreview(result);
          setPreviewDeadline(result.insideDeadline);
          setTermsAccepted(false);
          setServerErrors({});
        })
        .catch((cause: unknown) => {
          if (controller.signal.aborted) return;
          if (cause instanceof ApiError) {
            setServerErrors(Object.fromEntries(Object.entries(cause.errors).map(([field, messages]) => [field, messages.join(', ')])));
            if (cause.code === 'inside_cancellation_deadline') {
              setConflict({ variant: 'deadline', dates: cause.dates });
            }
            setMessage(cause.message);
          } else {
            setMessage(cause instanceof Error ? cause.message : 'Booking terms could not be previewed.');
          }
          setPreview(null);
        })
        .finally(() => {
          requestControllers.current.delete(controller);
          if (!controller.signal.aborted) setPreviewLoading(false);
        });
    }, 350);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
      requestControllers.current.delete(controller);
    };
  }, [previewKey, refreshPreviewVersion, referencesLoading]);

  useEffect(() => () => {
    for (const controller of requestControllers.current) controller.abort();
  }, []);

  function updateField(action: () => void) {
    clearServerErrors();
    setTermsAccepted(false);
    action();
  }

  function changeBranches(ids: number[]) {
    const eligible = ids.length
      ? libraries.filter((library) => library.branchIds.some((id) => ids.includes(id))).map((library) => library.id)
      : libraries.map((library) => library.id);
    updateField(() => {
      setBranchIds(ids);
      setLibraryIds((current) => current.filter((id) => eligible.includes(id)));
    });
  }

  function setSelected(bookId: number, checked: boolean) {
    updateField(() => {
      setSelectedIds((current) => checked
        ? [...new Set([...current, bookId])]
        : current.filter((id) => id !== bookId));
    });
  }

  async function loadAllMatching() {
    setSelectAllLoading(true);
    setSelectionError(null);
    try {
      const filters = { branches: branchIds, libraries: libraryIds, genres: genreIds };
      const filterQuery = catalogFilters(filters).toString();
      const ids = await api.get<number[]>(`/books/ids${filterQuery ? `?${filterQuery}` : ''}`);
      const allBooks: CatalogBook[] = [];
      let skip = 0;
      let hasMore = true;
      while (hasMore) {
        const page = await api.get<BookPage>(`/books?${catalogQuery(filters, skip, 100).toString()}`);
        allBooks.push(...page.items);
        hasMore = page.hasMore;
        skip = page.nextSkip ?? skip + page.items.length;
      }
      setBooksById((current) => new Map([...current, ...allBooks.map((book) => [book.id, book] as const)]));
      updateField(() => setSelectedIds((current) => [...new Set([...current, ...ids])]));
    } catch (cause) {
      setSelectionError(cause instanceof Error ? cause.message : 'Matching books could not be selected.');
    } finally {
      setSelectAllLoading(false);
    }
  }

  async function loadMoreCandidates() {
    setMoreLoading(true);
    const controller = new AbortController();
    requestControllers.current.add(controller);
    try {
      const page = await api.get<BookPage>(`/books?${query.replace('skip=0', `skip=${candidateBooks.length}`)}`, controller.signal);
      setCandidateBooks((current) => [...current, ...page.items]);
      setBooksById((current) => new Map([...current, ...page.items.map((book) => [book.id, book] as const)]));
      setCandidateHasMore(page.hasMore);
    } catch (cause) {
      if (!controller.signal.aborted) setSelectionError(cause instanceof Error ? cause.message : 'More candidate books could not be loaded.');
    } finally {
      requestControllers.current.delete(controller);
      if (!controller.signal.aborted) setMoreLoading(false);
    }
  }

  function openConflictFromPreview() {
    if (previewDeadline?.length) setConflict({ variant: 'deadline', dates: previewDeadline });
  }

  function returnToRoster() {
    navigate(`/roster${location.search}`);
  }

  async function submit(event?: FormEvent<HTMLFormElement>) {
    event?.preventDefault();
    clearServerErrors();
    if (validationErrors.length) {
      setServerErrors(errorsByField(validationErrors));
      return;
    }
    if (!preview || !termsAccepted) {
      setMessage(!preview ? 'Wait for the booking terms preview to finish.' : 'Agree to the booking terms before saving.');
      return;
    }
    if (previewDeadline?.length) {
      setConflict({ variant: 'deadline', dates: previewDeadline });
      return;
    }
    setBusy(true);
    setMessage(null);
    try {
      const bookIds = [...selectedBookIds];
      const activeRules = await api.post<ActiveRuleDto[]>('/bookings/active-rules/query', { bookIds });
      const localConflicts = bookIds.flatMap((bookId) => {
        const book = booksById.get(bookId);
        if (!book) return [];
        const requestRule = {
          id: 0,
          bookId,
          referenceNumber: 'REQUEST',
          ownerName: null,
          status: 'Active' as const,
          time,
          schedule,
        };
        const conflicts = findConflicts(
          requestRule,
          activeRules.filter((rule) => rule.bookId === bookId).map(activeRuleToDomain),
          new Date().toISOString(),
        );
        return conflicts.map((item) => ({
          bookId,
          bookTitle: book.title,
          date: item.date,
          startTime: item.startTime,
          endTime: item.endTime,
          otherReferenceNumber: item.otherReferenceNumber,
          otherUserName: item.otherUserName ?? null,
        }));
      });
      if (localConflicts.length) {
        setConflict({ variant: 'clash', conflicts: localConflicts });
        return;
      }

      const prices = Object.fromEntries(preview.books.map((book) => [book.bookId, book.hourlyPrice]));
      const result = await api.post<CreatedBookings>('/bookings', {
        bookIds,
        startTime: `${startTime}:00`,
        endTime: `${endTime}:00`,
        schedule,
        remark: remark.trim() || null,
        acceptedRuleSetVersion: preview.terms.ruleSetVersion,
        acceptedPrices: prices,
        acceptedTerms: termsAccepted,
      });
      setSuccess(result);
    } catch (cause) {
      if (cause instanceof ApiError) {
        setServerErrors(Object.fromEntries(Object.entries(cause.errors).map(([field, messages]) => [field, messages.join(', ')])));
        if (cause.code === 'clash') {
          setConflict({ variant: 'clash', conflicts: cause.conflicts });
          return;
        }
        if (cause.code === 'inside_cancellation_deadline') {
          setConflict({ variant: 'deadline', dates: cause.dates });
          return;
        }
        if (cause.code === 'terms_changed') {
          setTermsAccepted(false);
          setPreview(null);
          setMessage('Terms or prices changed. Review the refreshed preview and agree again before saving.');
          setRefreshPreviewVersion((version) => version + 1);
          return;
        }
        if (cause.code === 'lock_timeout' || cause.code === 'deadlock') {
          setRetryVisible(true);
          setMessage('The booking is temporarily busy. Nothing was saved; retry when ready.');
          return;
        }
        setMessage(cause.message);
      } else {
        setMessage(cause instanceof Error ? cause.message : 'The booking could not be saved.');
      }
    } finally {
      setBusy(false);
    }
  }

  function fieldUpdate(setter: (value: string) => void, value: string) {
    updateField(() => setter(value));
  }

  const selectedBranchOptions = branches.filter((branch) => branchIds.includes(branch.id));
  const selectedLibraryOptions = branchLibraries.filter((library) => libraryIds.includes(library.id));
  const selectedGenreOptions = genres.filter((genre) => genreIds.includes(genre.id));

  return (
    <>
      <SlidePanel open titleId="create-booking-title" onClose={returnToRoster}>
        <Box className="panel-header">
          <Box>
            <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>NEW RESERVATION</Typography>
            <Typography id="create-booking-title" variant="h2">Create a booking</Typography>
          </Box>
          <IconButton aria-label="Close create booking panel" onClick={returnToRoster}><CloseRounded /></IconButton>
        </Box>
        <Box component="form" onSubmit={(event) => void submit(event)} className="panel-form">
          <Stack spacing={2.5} className="panel-body">
            <FormControl>
              <FormLabel id="scope-label">Choose books</FormLabel>
              <RadioGroup
                row
                aria-labelledby="scope-label"
                value={scope}
                onChange={(event) => updateField(() => {
                  setScope(event.target.value as Scope);
                  setServerErrors({});
                  setTermsAccepted(false);
                })}
              >
                <FormControlLabel value="single" control={<Radio />} label="One book" />
                <FormControlLabel value="multiple" control={<Radio />} label="Multiple books" />
              </RadioGroup>
            </FormControl>
            {scope === 'single' ? (
              <Autocomplete
                options={singleBooks}
                value={singleBooks.find((book) => book.id === singleBookId) ?? null}
                getOptionLabel={(book) => `${book.title} · ${book.libraryName}`}
                isOptionEqualToValue={(book, value) => book.id === value.id}
                onChange={(_, book) => updateField(() => setSingleBookId(book?.id ?? null))}
                renderInput={(params) => <TextField {...params} label="Book" required {...fieldInputProps(errors, 'bookIds')} />}
              />
            ) : (
              <Stack spacing={1.5}>
                <Box className="create-filter-grid">
                  <Autocomplete multiple options={branches} value={selectedBranchOptions} getOptionLabel={(item) => item.name} isOptionEqualToValue={(a, b) => a.id === b.id}
                    onChange={(_, values) => changeBranches(values.map((item) => item.id))}
                    renderInput={(params) => <TextField {...params} label="Branches" placeholder="All branches" />}
                    size="small"
                  />
                  <Autocomplete multiple options={branchLibraries} value={selectedLibraryOptions} getOptionLabel={(item) => item.name} isOptionEqualToValue={(a, b) => a.id === b.id}
                    onChange={(_, values) => updateField(() => setLibraryIds(values.map((item) => item.id)))}
                    renderInput={(params) => <TextField {...params} label="Libraries" placeholder="All libraries" />}
                    size="small"
                  />
                  <Autocomplete multiple options={genres} value={selectedGenreOptions} getOptionLabel={(item) => item.name} isOptionEqualToValue={(a, b) => a.id === b.id}
                    onChange={(_, values) => updateField(() => setGenreIds(values.map((item) => item.id)))}
                    renderInput={(params) => <TextField {...params} label="Genres" placeholder="All genres" />}
                    size="small"
                  />
                </Box>
                <Card variant="outlined" className="candidate-list">
                  <Box className="candidate-list-heading">
                    <Typography variant="body2" sx={{ fontWeight: 700 }}>
                      Matching books · {selectedIds.length} selected
                    </Typography>
                    <Button size="small" startIcon={<SelectAllRounded />} onClick={() => void loadAllMatching()} disabled={selectAllLoading || candidateLoading || candidateTotal === 0}>
                      {selectAllLoading ? 'Selecting…' : `Select all ${candidateTotal} matching`}
                    </Button>
                  </Box>
                  {selectionError && <Alert severity="error">{selectionError}</Alert>}
                  {candidateLoading ? (
                    <Box className="candidate-loading"><CircularProgress size={22} /></Box>
                  ) : candidateBooks.length === 0 ? (
                    <Box className="candidate-loading"><Typography color="text.secondary">No books match these filters.</Typography></Box>
                  ) : (
                    <Box>
                      {candidateBooks.map((book) => (
                        <FormControlLabel
                          key={book.id}
                          className="candidate-row"
                          control={<Checkbox checked={selectedIds.includes(book.id)} onChange={(event) => setSelected(book.id, event.target.checked)} slotProps={{ input: { 'aria-label': `Select ${book.title}` } }} />}
                          label={
                            <Box>
                              <Typography variant="body2" sx={{ fontWeight: 650 }}>{book.title}</Typography>
                              <Typography variant="caption" color="text.secondary">{book.libraryName} · {book.timeZoneId}</Typography>
                            </Box>
                          }
                        />
                      ))}
                    </Box>
                  )}
                  {candidateHasMore && (
                    <Box className="candidate-more">
                      <Button size="small" onClick={() => void loadMoreCandidates()} disabled={moreLoading}>
                        {moreLoading ? <CircularProgress size={16} sx={{ mr: 1 }} /> : null}
                        See more candidates
                      </Button>
                    </Box>
                  )}
                </Card>
                <Typography variant="caption" color="text.secondary">
                  A booking is created for each selected book in its library’s local time zone. There is no selection limit.
                </Typography>
              </Stack>
            )}
            {errors.bookIds && <Typography variant="caption" color="error">{errors.bookIds}</Typography>}
            {selectedBooks.length > 0 && (
              <Alert severity="info" icon={false}>
                <Typography variant="body2" sx={{ fontWeight: 700 }}>Owner time zone{ownerZones.length > 1 ? 's' : ''}</Typography>
                <Typography variant="caption">{ownerZones.join(' · ')}</Typography>
              </Alert>
            )}
            <Box>
              <Typography variant="h3" sx={{ mb: 1.5 }}>Time</Typography>
              <Box className="time-fields">
                <TextField label="Start time" type="time" value={startTime} onChange={(event) => fieldUpdate(setStartTime, event.target.value)} slotProps={{ inputLabel: { shrink: true } }} {...fieldInputProps(errors, 'time.start')} />
                <TextField label="End time" type="time" value={endTime} onChange={(event) => fieldUpdate(setEndTime, event.target.value)} slotProps={{ inputLabel: { shrink: true } }} {...fieldInputProps(errors, 'time.end')} />
              </Box>
            </Box>
            <Box>
              <Typography variant="h3" sx={{ mb: 1.5 }}>Schedule</Typography>
              <FormControl>
                <RadioGroup
                  row
                  value={scheduleKind}
                  onChange={(event) => updateField(() => {
                    setScheduleKind(event.target.value as ScheduleKind);
                    setTermsAccepted(false);
                  })}
                >
                  <FormControlLabel value="SingleDate" control={<Radio />} label="Single date" />
                  <FormControlLabel value="Recurrence" control={<Radio />} label="Recurring" />
                </RadioGroup>
              </FormControl>
              {scheduleKind === 'SingleDate' ? (
                <TextField label="Date" type="date" fullWidth value={singleDate} onChange={(event) => fieldUpdate(setSingleDate, event.target.value)} slotProps={{ inputLabel: { shrink: true } }} {...fieldInputProps(errors, 'date')} />
              ) : (
                <Stack spacing={1.5}>
                  <Box className="time-fields">
                    <TextField label="Period starts" type="date" value={periodStart} onChange={(event) => fieldUpdate(setPeriodStart, event.target.value)} slotProps={{ inputLabel: { shrink: true } }} {...fieldInputProps(errors, 'period.start')} />
                    <TextField label="Period ends" type="date" value={periodEnd} onChange={(event) => fieldUpdate(setPeriodEnd, event.target.value)} slotProps={{ inputLabel: { shrink: true } }} {...fieldInputProps(errors, 'period.end')} />
                  </Box>
                  <FormControl>
                    <FormLabel id="recurrence-interval-label">Repeat</FormLabel>
                    <RadioGroup row aria-labelledby="recurrence-interval-label" value={interval} onChange={(event) => updateField(() => setInterval(event.target.value as Interval))}>
                      <FormControlLabel value="Daily" control={<Radio />} label="Daily" />
                      <FormControlLabel value="Weekly" control={<Radio />} label="Weekly" />
                      <FormControlLabel value="Monthly" control={<Radio />} label="Monthly" />
                    </RadioGroup>
                  </FormControl>
                  <TextField label="Every" type="number" value={every} onChange={(event) => updateField(() => setEvery(event.target.value === '' ? '' : Number(event.target.value)))} slotProps={{ htmlInput: { min: 1, step: 1 } }} {...fieldInputProps(errors, 'schedule.every')} helperText={errors['schedule.every'] ?? `Repeat every ${every || '…'} ${interval.toLowerCase()}${Number(every) === 1 ? '' : 's'}`} />
                  {interval === 'Weekly' && (
                    <FormControl error={Boolean(errors['schedule.weekdays'])}>
                      <FormLabel id="weekday-label">On these weekdays</FormLabel>
                      <FormGroup row aria-labelledby="weekday-label">
                        {weekDays.map((item) => (
                          <FormControlLabel key={item.day} label={item.label} control={
                            <Checkbox
                              checked={weekdays.includes(item.day)}
                              onChange={(event) => updateField(() => setWeekdays((current) => event.target.checked
                                ? [...current, item.day].sort((a, b) => a - b)
                                : current.filter((day) => day !== item.day)))}
                            />
                          } />
                        ))}
                      </FormGroup>
                      {errors['schedule.weekdays'] && <Typography variant="caption" color="error">{errors['schedule.weekdays']}</Typography>}
                    </FormControl>
                  )}
                  {interval === 'Monthly' && (
                    <TextField label="Day of month" type="number" value={dayOfMonth} onChange={(event) => updateField(() => setDayOfMonth(event.target.value === '' ? '' : Number(event.target.value)))} slotProps={{ htmlInput: { min: 1, max: 31, step: 1 } }} {...fieldInputProps(errors, 'schedule.dayOfMonth')} helperText={errors['schedule.dayOfMonth'] ?? 'Dates that do not exist in a month are skipped.'} />
                  )}
                  {errors['period.end'] && scheduleKind === 'Recurrence' && !fieldInputProps(errors, 'period.end').helperText && <Typography variant="caption" color="error">{errors['period.end']}</Typography>}
                </Stack>
              )}
            </Box>
            <TextField
              label="Remark (optional)"
              value={remark}
              onChange={(event) => fieldUpdate(setRemark, event.target.value)}
              multiline
              minRows={2}
              maxRows={4}
              slotProps={{ htmlInput: { maxLength: 500 } }}
              helperText={`${remark.length}/500`}
            />
            {Object.keys(errors).length > 0 && (
              <Alert severity="error">Please correct the highlighted booking details before continuing.</Alert>
            )}
            <Box>
              <Typography variant="h3" sx={{ mb: 1.2 }}>Terms & pricing</Typography>
              {previewLoading && <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}><CircularProgress size={18} /><Typography variant="body2">Updating booking preview…</Typography></Stack>}
              {!preview && !previewLoading && !validationErrors.length && <Typography variant="body2" color="text.secondary">Select a valid book and schedule to load current terms.</Typography>}
              {preview && (
                <Card variant="outlined" className="terms-card">
                  <CardContent sx={{ p: 2 }}>
                    <Stack spacing={1.2}>
                      <Typography variant="body2" sx={{ fontWeight: 700 }}>
                        Terms version {preview.terms.ruleSetVersion} · {preview.terms.currency}
                      </Typography>
                      <Typography variant="body2">
                        Cancellation deadline: {preview.terms.cancellationDeadlineMinutes / 60} hours before the start.
                      </Typography>
                      <Typography variant="body2">
                        Refund: {preview.terms.refundMode === 'RefundOnCancellation'
                          ? `${preview.terms.refundPercent}% · completed after ${preview.terms.refundCompletionHours} hours`
                          : 'No cancellation refund'}
                      </Typography>
                      {preview.books.map((book) => (
                        <Box key={book.bookId} className="preview-book">
                          <Typography variant="body2" sx={{ fontWeight: 650 }}>{book.bookTitle} · {book.libraryName}</Typography>
                          <Typography variant="caption" color="text.secondary">
                            {formatMoney(book.occurrencePrice, preview.terms.currency)} per occurrence · {book.dateCount} dates · First: {book.firstDates[0] ?? '—'}
                          </Typography>
                          {book.firstDeadlineUtc && (
                            <Typography variant="caption" sx={{ display: 'block' }} color="text.secondary">
                              First cancellation deadline: {new Date(book.firstDeadlineUtc).toLocaleString()}
                            </Typography>
                          )}
                        </Box>
                      ))}
                      {previewDeadline.length > 0 && (
                        <Alert severity="warning" action={<Button color="inherit" size="small" onClick={openConflictFromPreview}>Review dates</Button>}>
                          {previewDeadline.length} occurrence{previewDeadline.length === 1 ? '' : 's'} fall inside the cancellation deadline. Nothing will be saved.
                        </Alert>
                      )}
                      <FormControlLabel
                        control={<Checkbox checked={termsAccepted} onChange={(event) => setTermsAccepted(event.target.checked)} />}
                        label="I agree to the displayed booking terms and prices."
                      />
                    </Stack>
                  </CardContent>
                </Card>
              )}
            </Box>
            {message && (
              <Alert
                severity={retryVisible ? 'warning' : 'error'}
                action={retryVisible ? <Button color="inherit" size="small" disabled={busy} onClick={() => void submit()}>Retry</Button> : undefined}
                onClose={() => setMessage(null)}
              >
                {message}
              </Alert>
            )}
          </Stack>
          <Box className="panel-actions">
            <Button onClick={returnToRoster} color="inherit">Cancel</Button>
            <Button
              type="submit"
              variant="contained"
              disabled={busy || referencesLoading || validationErrors.length > 0 || !preview || previewLoading || !termsAccepted || Boolean(previewDeadline?.length)}
              startIcon={busy ? <CircularProgress size={16} color="inherit" /> : <DoneRounded />}
            >
              {busy ? 'Saving…' : `Create ${selectedBookIds.length > 1 ? `${selectedBookIds.length} bookings` : 'booking'}`}
            </Button>
          </Box>
        </Box>
      </SlidePanel>
      <ConflictModal
        open={Boolean(conflict)}
        variant={conflict?.variant ?? 'clash'}
        conflicts={conflict?.conflicts}
        dates={conflict?.dates}
        onClose={() => setConflict(null)}
      />
      <Dialog open={Boolean(success)} onClose={returnToRoster} fullWidth maxWidth="sm" aria-labelledby="booking-success-title">
        <DialogTitle id="booking-success-title">Booking saved</DialogTitle>
        <DialogContent dividers>
          <Typography color="text.secondary" sx={{ mb: 1.5 }}>
            {success?.bookings.length === 1 ? 'Your booking reference is:' : `${success?.bookings.length ?? 0} bookings were created. Your reference numbers are:`}
          </Typography>
          <Stack spacing={1}>
            {success?.bookings.map((booking) => (
              <Alert key={booking.id} severity="success" icon={false}>
                <Typography sx={{ fontWeight: 700 }}>{booking.referenceNumber}</Typography>
                <Typography variant="caption">{booking.bookTitle} · {booking.libraryName}</Typography>
              </Alert>
            ))}
          </Stack>
        </DialogContent>
        <DialogActions><Button onClick={returnToRoster} variant="contained">Back to roster</Button></DialogActions>
      </Dialog>
    </>
  );
}
