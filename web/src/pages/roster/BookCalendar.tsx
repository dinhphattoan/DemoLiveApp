import { useEffect, useState } from 'react';
import { Alert, Box, Breadcrumbs, Button, Card, CircularProgress, IconButton, Stack, Typography } from '@mui/material';
import { ArrowBackRounded, ChevronLeftRounded, ChevronRightRounded } from '@mui/icons-material';
import dayjs from 'dayjs';
import { api } from '../../api/client';
import type { Branch, LibrarySection, RosterEntry } from './types';

type Props = {
  libraryId: number;
  bookId: number;
  date: string;
  today: string;
  refreshVersion: number;
  branches: Branch[];
  onBranch: (branchId: number) => void;
  onLibrary: () => void;
  onDate: (date: string) => void;
  onClose: () => void;
  onBooking: (entry: RosterEntry) => void;
};

function BookingSpan({ entry, onBooking }: { entry: RosterEntry; onBooking: Props['onBooking'] }) {
  const label = `${entry.startTime.slice(0, 5)}-${entry.endTime.slice(0, 5)} ${entry.referenceNumber}`;
  return (
    <Box
      component="span"
      role="button"
      tabIndex={0}
      className={`calendar-booking ${entry.isMine ? 'calendar-booking-mine' : ''}`}
      aria-label={`${label}, ${entry.isMine ? 'Booked by me' : entry.ownerName ?? 'another member'}, ${entry.state}`}
      title={label}
      onClick={(event) => { event.stopPropagation(); onBooking(entry); }}
      onKeyDown={(event) => {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          event.stopPropagation();
          onBooking(entry);
        }
      }}
    >
      {label}
    </Box>
  );
}

export function BookCalendar({ libraryId, bookId, date, today, refreshVersion, branches, onBranch, onLibrary, onDate, onClose, onBooking }: Props) {
  const month = dayjs(date).startOf('month');
  const from = month.format('YYYY-MM-DD');
  const to = month.endOf('month').format('YYYY-MM-DD');
  const [section, setSection] = useState<LibrarySection | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [retry, setRetry] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);
    setSection(null);
    const query = new URLSearchParams({ bookId: String(bookId), from, to });
    api.get<LibrarySection>(`/roster/libraries/${libraryId}?${query}`, controller.signal)
      .then(setSection)
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'The calendar could not be loaded.');
      })
      .finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [libraryId, bookId, from, to, refreshVersion, retry]);

  const book = section?.books.find((item) => item.bookId === bookId);
  const entries = [...(book?.entries ?? [])].sort((a, b) =>
    a.startTime.localeCompare(b.startTime) || a.endTime.localeCompare(b.endTime) || a.bookingId - b.bookingId);
  const firstCell = month.subtract(month.day(), 'day');
  const cellCount = Math.ceil((month.day() + month.daysInMonth()) / 7) * 7;
  const days = Array.from({ length: cellCount }, (_, index) => firstCell.add(index, 'day'));
  const selectedEntries = entries.filter((entry) => entry.date === date);

  return (
    <Stack spacing={2}>
      <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ alignItems: { xs: 'flex-start', sm: 'center' }, gap: 2 }}>
        <Button onClick={onClose} startIcon={<ArrowBackRounded />} sx={{ flexShrink: 0 }}>Back to book list</Button>
        <Box>
          <Breadcrumbs aria-label="Book location" separator="›">
            {branches.length > 0 && (
              <Box component="span">
                {branches.map((branch, index) => (
                  <Box component="span" key={branch.id}>
                    {index > 0 && ', '}
                    <Button className="calendar-breadcrumb" onClick={() => onBranch(branch.id)}>{branch.name}</Button>
                  </Box>
                ))}
              </Box>
            )}
            {section && <Button className="calendar-breadcrumb" onClick={onLibrary}>{section.libraryName}</Button>}
            <Typography component="h2" variant="h2" aria-current="page">{book?.title ?? 'Book calendar'}</Typography>
          </Breadcrumbs>
          {section && <Typography variant="body2" color="text.secondary">{section.timeZoneId}</Typography>}
        </Box>
      </Stack>
      <Box className="book-calendar-layout">
        <Card sx={{ minWidth: 0 }}>
          <Stack direction="row" sx={{ alignItems: 'center', gap: 1, p: 2 }}>
            <Button variant="outlined" onClick={() => onDate(today)}>Today</Button>
            <IconButton aria-label="Previous month" onClick={() => onDate(month.subtract(1, 'month').format('YYYY-MM-DD'))}><ChevronLeftRounded /></IconButton>
            <IconButton aria-label="Next month" onClick={() => onDate(month.add(1, 'month').format('YYYY-MM-DD'))}><ChevronRightRounded /></IconButton>
            <Typography component="h3" sx={{ fontWeight: 700 }}>{month.format('MMMM YYYY')}</Typography>
          </Stack>
          {loading ? <Box sx={{ p: 3 }} role="status"><CircularProgress aria-label="Loading calendar" /></Box> : error ? (
            <Alert severity="error" action={<Button onClick={() => setRetry((value) => value + 1)}>Retry</Button>}>{error}</Alert>
          ) : !book ? <Alert severity="error">This book is not available in this library.</Alert> : (
            <Box sx={{ overflowX: 'auto' }}>
              <Box className="book-calendar-grid" role="grid" aria-label={`${book.title}, ${month.format('MMMM YYYY')}`}>
                <Box role="row" className="calendar-week">
                  {['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'].map((day) => (
                    <Box role="columnheader" key={day} className="calendar-weekday">{day}</Box>
                  ))}
                </Box>
                {Array.from({ length: cellCount / 7 }, (_, week) => (
                  <Box role="row" key={week} className="calendar-week">
                    {days.slice(week * 7, week * 7 + 7).map((day) => {
                      const key = day.format('YYYY-MM-DD');
                      const inMonth = day.month() === month.month();
                      const dayEntries = inMonth ? entries.filter((entry) => entry.date === key) : [];
                      return (
                        <Box
                          key={key}
                          role="gridcell"
                          tabIndex={inMonth ? 0 : -1}
                          aria-label={key}
                          aria-selected={key === date}
                          className={`calendar-day ${inMonth ? '' : 'calendar-outside'} ${key === date ? 'calendar-selected' : ''}`}
                          onClick={() => onDate(key)}
                          onKeyDown={(event) => {
                            if (event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) {
                              event.preventDefault();
                              onDate(key);
                            }
                          }}
                        >
                          <span className={key === today ? 'calendar-today' : ''}>{day.date()}</span>
                          {dayEntries.slice(0, 3).map((entry) => (
                            <BookingSpan key={`${entry.bookingId}-${key}`} entry={entry} onBooking={onBooking} />
                          ))}
                          {dayEntries.length > 3 && (
                            <Button
                              className="booking-overflow"
                              size="small"
                              aria-label={`View all ${dayEntries.length} bookings on ${key}`}
                              onClick={(event) => { event.stopPropagation(); onDate(key); }}
                            >
                              +{dayEntries.length - 3} more
                            </Button>
                          )}
                        </Box>
                      );
                    })}
                  </Box>
                ))}
              </Box>
            </Box>
          )}
        </Card>
        <Card component="aside" aria-label="Selected date bookings" sx={{ p: 2.5 }}>
          <Typography component="h3" sx={{ fontWeight: 700, mb: 2 }}>{dayjs(date).format('DD/MM/YYYY')}</Typography>
          {!loading && !error && book && (selectedEntries.length ? (
            <Stack spacing={2}>
              {selectedEntries.map((entry) => (
                <Box key={entry.bookingId} sx={{ borderLeft: '3px solid', borderColor: entry.isMine ? '#4d8d6a' : '#d49b69', pl: 1.5 }}>
                  <Typography variant="body2" sx={{ fontWeight: 700 }}>{entry.startTime.slice(0, 5)}-{entry.endTime.slice(0, 5)}</Typography>
                  <BookingSpan entry={entry} onBooking={onBooking} />
                  <Typography variant="caption" color="text.secondary">{entry.isMine ? 'Booked by me' : entry.ownerName} · {entry.state}</Typography>
                </Box>
              ))}
            </Stack>
          ) : <Typography color="text.secondary">No bookings on this date.</Typography>)}
        </Card>
      </Box>
    </Stack>
  );
}
