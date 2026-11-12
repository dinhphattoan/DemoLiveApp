import { useEffect, useMemo, useRef, useState } from 'react';
import { Outlet, useSearchParams, useNavigate } from 'react-router-dom';
import {
  Alert,
  Autocomplete,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  IconButton,
  InputAdornment,
  Skeleton,
  Stack,
  TextField,
  Tooltip,
  Typography,
} from '@mui/material';
import { AccessTimeRounded, RefreshRounded, SearchRounded } from '@mui/icons-material';
import { api } from '../../api/client';
import { apiRosterQuery, parseRosterFilters, updateRosterQuery, type RosterFilters } from './query';
import { genreColor } from './genreColors';
import { BookCalendar } from './BookCalendar';
import type { Branch, Genre, Library, LibrarySection, RosterEntry, RosterResponse } from './types';
import '../../styles.css';

function localDate(date: Date): string {
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

function addCalendarDays(value: string, days: number): string {
  const [year, month, day] = value.split('-').map(Number);
  const date = new Date(0);
  date.setFullYear(year!, month! - 1, day! + days);
  return localDate(date);
}

function defaultWindow(): { from: string; to: string } {
  const from = localDate(new Date());
  return { from, to: addCalendarDays(from, 6) };
}

function FilterAutocomplete<T extends { id: number; name: string }>({
  label,
  options,
  value,
  onChange,
}: {
  label: string;
  options: T[];
  value: number[];
  onChange: (ids: number[]) => void;
}) {
  return (
    <Autocomplete
      multiple
      options={options}
      value={options.filter((option) => value.includes(option.id))}
      getOptionLabel={(option) => option.name}
      isOptionEqualToValue={(option, selected) => option.id === selected.id}
      onChange={(_, selected) => onChange(selected.map((option) => option.id))}
      renderInput={(params) => <TextField {...params} label={label} placeholder={value.length ? '' : 'All'} />}
      renderValue={(selected, getItemProps) => selected.map((option, index) => {
        const { key, ...itemProps } = getItemProps({ index });
        return <Chip key={key} label={option.name} size="small" {...itemProps} />;
      })}
      size="small"
      limitTags={2}
      fullWidth
    />
  );
}

function GenreFilter({
  options,
  value,
  onChange,
}: {
  options: Genre[];
  value: number[];
  onChange: (ids: number[]) => void;
}) {
  return (
    <Autocomplete
      multiple
      options={options}
      value={options.filter((option) => value.includes(option.id))}
      getOptionLabel={(option) => option.name}
      isOptionEqualToValue={(option, selected) => option.id === selected.id}
      onChange={(_, selected) => onChange(selected.map((option) => option.id))}
      renderOption={(props, option) => (
        <Box component="li" {...props} key={option.id} sx={{ display: 'flex', gap: 1.2, alignItems: 'center' }}>
          <Box sx={{ width: 10, height: 10, borderRadius: '50%', bgcolor: genreColor(option.color) }} />
          {option.name}
        </Box>
      )}
      renderInput={(params) => <TextField {...params} label="Genres" placeholder={value.length ? '' : 'All'} />}
      renderValue={(selected, getItemProps) => selected.map((option, index) => {
        const { key, ...itemProps } = getItemProps({ index });
        return <Chip key={key} label={option.name} size="small" sx={{ bgcolor: `${genreColor(option.color)}25` }} {...itemProps} />;
      })}
      size="small"
      limitTags={2}
      fullWidth
    />
  );
}

function OwnershipLegend() {
  return (
    <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
      <Typography variant="caption" color="text.secondary">Booking ownership:</Typography>
      <Chip size="small" variant="outlined" label="Booked by me" sx={{ borderColor: '#4d8d6a', color: '#286546' }} />
      <Chip size="small" variant="outlined" label="Booked by someone else" sx={{ borderColor: '#d49b69', color: '#8a552d' }} />
    </Stack>
  );
}

function timeText(value: string): string {
  return value.slice(0, 5);
}

function OccurrenceChip({ entry, onClick }: { entry: RosterEntry; onClick: () => void }) {
  const owner = entry.isMine ? 'Booked by me' : `Booked by ${entry.ownerName ?? 'another member'}`;
  const stateColor = entry.state === 'InProgress' ? 'warning' : entry.state === 'Returned' ? 'default' : 'success';
  return (
    <Tooltip title={`${owner} · ${entry.state}`}>
      <Chip
        clickable
        onClick={(event) => { event.stopPropagation(); onClick(); }}
        aria-label={`${entry.referenceNumber}, ${entry.date}, ${timeText(entry.startTime)} to ${timeText(entry.endTime)}, ${owner}, ${entry.state}`}
        label={
          <Box component="span" className="occurrence-label">
            <span>{entry.date}</span>
            <AccessTimeRounded sx={{ fontSize: 14 }} />
            <span>{timeText(entry.startTime)}–{timeText(entry.endTime)}</span>
            <span>· {entry.referenceNumber}</span>
            {!entry.isMine && entry.ownerName && <span>· {entry.ownerName}</span>}
            <Chip size="small" color={stateColor} label={entry.state === 'InProgress' ? 'In progress' : entry.state} sx={{ height: 20, ml: 0.4 }} />
          </Box>
        }
        sx={{
          maxWidth: '100%',
          height: 'auto',
          py: 0.5,
          borderColor: entry.isMine ? '#4d8d6a' : '#d49b69',
          bgcolor: entry.isMine ? '#f0f8f3' : '#fff7ef',
          '&&:hover, &&:focus-visible': {
            bgcolor: entry.isMine ? '#d9ece1' : '#f8e6d3',
            boxShadow: '0 0 0 2px currentColor',
            '& .occurrence-label': { textDecoration: 'underline' },
          },
          '& .MuiChip-label': { display: 'block', whiteSpace: 'normal', px: 1.1 },
        }}
        variant="outlined"
      />
    </Tooltip>
  );
}

function BookRow({
  book,
  genres,
  onBooking,
  onCalendar,
}: {
  book: LibrarySection['books'][number];
  genres: Map<number, Genre>;
  onBooking: (entry: RosterEntry) => void;
  onCalendar: (date?: string) => void;
}) {
  const firstHiddenEntry = book.entries[6];
  return (
    <Box className="roster-book-row" onClick={() => onCalendar()}>
      <Box className="roster-book-info">
        <Button className="roster-book-title" variant="text" onClick={(event) => { event.stopPropagation(); onCalendar(); }} sx={{ p: 0, fontWeight: 700, textAlign: 'left', justifyContent: 'flex-start' }} aria-label={`Open calendar for ${book.title}`}>{book.title}</Button>
        <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.6, mt: 0.75 }}>
          {book.genreIds.map((id) => {
            const genre = genres.get(id);
            return genre ? (
              <Chip
                key={id}
                size="small"
                label={genre.name}
                sx={{
                  bgcolor: `${genreColor(genre.color)}20`,
                  color: '#34433f',
                  height: 22,
                  fontSize: 11,
                }}
              />
            ) : null;
          })}
        </Stack>
      </Box>
      <Stack direction="row" className="roster-occurrences" sx={{ flexWrap: 'wrap', gap: 0.75 }}>
        {book.entries.length === 0
          ? <Typography variant="body2" color="text.secondary" sx={{ py: 0.5 }}>No bookings in this window</Typography>
          : book.entries.slice(0, 6).map((entry) => (
              <OccurrenceChip key={`${entry.bookingId}-${entry.date}`} entry={entry} onClick={() => onBooking(entry)} />
            ))}
        {firstHiddenEntry && (
          <Button
            className="booking-overflow"
            size="small"
            aria-label={`View ${book.entries.length - 6} more bookings for ${book.title}`}
            onClick={(event) => { event.stopPropagation(); onCalendar(firstHiddenEntry.date); }}
          >
            +{book.entries.length - 6} more
          </Button>
        )}
      </Stack>
    </Box>
  );
}

function SectionCard({
  section,
  genres,
  onBooking,
  onCalendar,
  onSeeMore,
  loadingMore,
}: {
  section: LibrarySection;
  genres: Map<number, Genre>;
  onBooking: (entry: RosterEntry) => void;
  onCalendar: (bookId: number, date?: string) => void;
  onSeeMore: (section: LibrarySection) => void;
  loadingMore: boolean;
}) {
  return (
    <Card className="library-section">
      <Box className="library-heading">
        <Box>
          <Typography variant="h3">{section.libraryName}</Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.4 }}>
            {section.timeZoneId} · {section.totalBooks} {section.totalBooks === 1 ? 'book' : 'books'}
          </Typography>
        </Box>
      </Box>
      {section.books.length === 0 ? (
        <Box className="roster-empty">
          <Typography color="text.secondary">No books match these filters.</Typography>
        </Box>
      ) : (
        <Box>
          {section.books.map((book) => (
            <BookRow key={book.bookId} book={book} genres={genres} onBooking={onBooking} onCalendar={(date) => onCalendar(book.bookId, date)} />
          ))}
        </Box>
      )}
      {section.hasMore && (
        <Box className="see-more">
          <Button onClick={() => onSeeMore(section)} disabled={loadingMore} variant="text">
            {loadingMore ? <CircularProgress size={18} sx={{ mr: 1 }} /> : null}
            See more books
          </Button>
        </Box>
      )}
    </Card>
  );
}

export function RosterLayout() {
  return (
    <>
      <RosterPage />
      <Outlet />
    </>
  );
}

export function RosterPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const navigate = useNavigate();
  const defaults = useMemo(defaultWindow, []);
  const currentFilters = useMemo(() => parseRosterFilters(searchParams), [searchParams]);
  const filters = useMemo<RosterFilters>(() => ({
    ...currentFilters,
    from: currentFilters.from || defaults.from,
    to: currentFilters.to || defaults.to,
  }), [currentFilters, defaults]);
  const query = useMemo(() => apiRosterQuery(filters).toString(), [filters]);
  const [branches, setBranches] = useState<Branch[]>([]);
  const [libraries, setLibraries] = useState<Library[]>([]);
  const [genres, setGenres] = useState<Genre[]>([]);
  const [sections, setSections] = useState<LibrarySection[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState<number[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [referenceInput, setReferenceInput] = useState(filters.ref);
  const [refreshVersion, setRefreshVersion] = useState(0);
  const moreControllers = useRef<Set<AbortController>>(new Set());
  const genresById = useMemo(() => new Map(genres.map((genre) => [genre.id, genre])), [genres]);
  const libraryOptions = useMemo(
    () => filters.branches.length
      ? libraries.filter((library) => library.branchIds.some((id) => filters.branches.includes(id)))
      : libraries,
    [libraries, filters.branches],
  );
  const filtersKey = searchParams.toString();
  const calendarBookId = Number(searchParams.get('calendarBook'));
  const calendarLibraryId = Number(searchParams.get('calendarLibrary'));
  const calendarOpen = Number.isSafeInteger(calendarBookId) && calendarBookId > 0 &&
    Number.isSafeInteger(calendarLibraryId) && calendarLibraryId > 0;
  const calendarToday = libraries.find((library) => library.id === calendarLibraryId)?.nowLocal.slice(0, 10) ?? defaults.from;
  const calendarBranches = branches.filter((branch) => branch.libraryIds.includes(calendarLibraryId) &&
    (filters.branches.length === 0 || filters.branches.includes(branch.id)));
  const calendarDateParam = searchParams.get('calendarDate') ?? '';
  const calendarDate = /^\d{4}-\d{2}-\d{2}$/.test(calendarDateParam) && !Number.isNaN(Date.parse(calendarDateParam))
    ? calendarDateParam : filters.from;

  function openCalendar(libraryId: number, bookId: number, date = filters.from) {
    const next = new URLSearchParams(searchParams);
    next.set('calendarLibrary', String(libraryId));
    next.set('calendarBook', String(bookId));
    next.set('calendarDate', date);
    setSearchParams(next);
  }

  function closeCalendar() {
    const next = new URLSearchParams(searchParams);
    for (const key of ['calendarLibrary', 'calendarBook', 'calendarDate']) next.delete(key);
    setSearchParams(next);
  }

  function updateFilters(update: Partial<RosterFilters>, replace = false) {
    const next = { ...filters, ...update };
    const query = updateRosterQuery(new URLSearchParams(searchParams), next);
    if (!replace) {
      for (const key of ['calendarLibrary', 'calendarBook', 'calendarDate']) query.delete(key);
    }
    setSearchParams(query, { replace });
  }

  useEffect(() => {
    if (!currentFilters.from || !currentFilters.to) {
      updateFilters({ from: filters.from, to: filters.to }, true);
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void Promise.all([
      api.get<Branch[]>('/branches', controller.signal),
      api.get<Genre[]>('/genres', controller.signal),
    ])
      .then(([branchRows, genreRows]) => {
        setBranches(branchRows);
        setGenres(genreRows);
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'Reference data could not be loaded.');
      });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    api.get<Library[]>('/libraries', controller.signal)
      .then(setLibraries)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'Library options could not be loaded.');
      });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    for (const active of moreControllers.current) active.abort();
    moreControllers.current.clear();
    setLoading(true);
    setError(null);
    api.get<RosterResponse>(`/roster?${query}`, controller.signal)
      .then((response) => setSections(response.sections))
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) {
          setSections([]);
          setError(cause instanceof Error ? cause.message : 'The roster could not be loaded.');
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [query, refreshVersion]);

  useEffect(() => () => {
    for (const controller of moreControllers.current) controller.abort();
  }, []);

  useEffect(() => {
    setReferenceInput(filters.ref);
  }, [filters.ref]);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      if (referenceInput !== filters.ref) updateFilters({ ref: referenceInput });
    }, 350);
    return () => window.clearTimeout(timer);
  }, [referenceInput]);

  function setBranchFilter(ids: number[]) {
    const eligible = ids.length
      ? libraries.filter((library) => library.branchIds.some((id) => ids.includes(id))).map((library) => library.id)
      : libraries.map((library) => library.id);
    updateFilters({
      branches: ids,
      libraries: filters.libraries.filter((id) => eligible.includes(id)),
    });
  }

  async function seeMore(section: LibrarySection) {
    const controller = new AbortController();
    moreControllers.current.add(controller);
    setLoadingMore((active) => [...active, section.libraryId]);
    const search = apiRosterQuery(filters, section.books.length);
    try {
      const updated = await api.get<LibrarySection>(
        `/roster/libraries/${section.libraryId}?${search.toString()}`,
        controller.signal,
      );
      setSections((current) => current.map((item) =>
        item.libraryId === section.libraryId
          ? { ...updated, books: [...item.books, ...updated.books] }
          : item,
      ));
    } catch (cause) {
      if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'More books could not be loaded.');
    } finally {
      moreControllers.current.delete(controller);
      setLoadingMore((active) => active.filter((id) => id !== section.libraryId));
    }
  }

  function openBooking(entry: RosterEntry) {
    navigate(`/roster/bookings/${entry.bookingId}?${filtersKey}`);
  }

  const dateRangeError = Boolean(filters.from && filters.to && (
    filters.from > filters.to ||
    (Date.parse(`${filters.to}T00:00:00Z`) - Date.parse(`${filters.from}T00:00:00Z`)) / 86_400_000 > 30
  ));

  return (
    <Stack spacing={2.5}>
      <Box className="page-heading-row">
        <Box>
          <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700, letterSpacing: '0.1em' }}>YOUR LIBRARIES</Typography>
          <Typography variant="h1" sx={{ mt: 0.5 }}>Library roster</Typography>
          <Typography color="text.secondary" sx={{ mt: 0.6 }}>Explore what is happening across your local libraries.</Typography>
        </Box>
        <Tooltip title="Refresh roster">
          <IconButton aria-label="Refresh roster" onClick={() => setRefreshVersion((version) => version + 1)} color="primary">
            <RefreshRounded />
          </IconButton>
        </Tooltip>
      </Box>
      <Card>
        <CardContent sx={{ p: { xs: 2, md: 2.5 } }}>
          <Stack spacing={2}>
            <Box className="roster-filter-grid">
              <FilterAutocomplete label="Branches" options={branches} value={filters.branches} onChange={(branchesSelected) => void setBranchFilter(branchesSelected)} />
              <FilterAutocomplete label="Libraries" options={libraryOptions} value={filters.libraries} onChange={(librariesSelected) => updateFilters({ libraries: librariesSelected })} />
              <GenreFilter options={genres} value={filters.genres} onChange={(genresSelected) => updateFilters({ genres: genresSelected })} />
              <TextField
                size="small"
                label="Reference number"
                placeholder="Starts with…"
                value={referenceInput}
                onChange={(event) => setReferenceInput(event.target.value)}
                slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchRounded color="action" /></InputAdornment> } }}
              />
              <TextField size="small" label="From" type="date" slotProps={{ inputLabel: { shrink: true } }} value={filters.from} onChange={(event) => updateFilters({ from: event.target.value })} error={dateRangeError} />
              <TextField size="small" label="To" type="date" slotProps={{ inputLabel: { shrink: true } }} value={filters.to} onChange={(event) => updateFilters({ to: event.target.value })} error={dateRangeError} helperText={dateRangeError ? 'Choose an inclusive window of at most 31 days.' : 'Up to 31 calendar days'} />
            </Box>
            <OwnershipLegend />
          </Stack>
        </CardContent>
      </Card>
      {error && <Alert severity="error" action={<Button color="inherit" size="small" onClick={() => setRefreshVersion((version) => version + 1)}>Retry</Button>}>{error}</Alert>}
      {dateRangeError && <Alert severity="error">The date window must be valid and no longer than 31 days.</Alert>}
      {calendarOpen ? (
        <BookCalendar
          libraryId={calendarLibraryId}
          bookId={calendarBookId}
          date={calendarDate}
          today={calendarToday}
          refreshVersion={refreshVersion}
          branches={calendarBranches}
          onBranch={(branchId) => updateFilters({ branches: [branchId], libraries: [] })}
          onLibrary={() => updateFilters({ branches: [], libraries: [calendarLibraryId] })}
          onDate={(date) => {
            const next = new URLSearchParams(searchParams);
            next.set('calendarDate', date);
            setSearchParams(next, { replace: true });
          }}
          onClose={closeCalendar}
          onBooking={openBooking}
        />
      ) : loading ? (
        <Stack spacing={2} aria-label="Loading roster">
          {[0, 1].map((item) => <Skeleton key={item} variant="rounded" height={150} />)}
        </Stack>
      ) : !error && sections.length === 0 ? (
        <Card><CardContent><Typography color="text.secondary">No libraries are available for this filter.</Typography></CardContent></Card>
      ) : (
        <Stack spacing={2}>
          {sections.map((section) => (
            <SectionCard
              key={section.libraryId}
              section={section}
              genres={genresById}
              onBooking={openBooking}
              onCalendar={(bookId, date) => openCalendar(section.libraryId, bookId, date)}
              onSeeMore={(selected) => void seeMore(selected)}
              loadingMore={loadingMore.includes(section.libraryId)}
            />
          ))}
        </Stack>
      )}
    </Stack>
  );
}
