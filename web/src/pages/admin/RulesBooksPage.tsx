import { useEffect, useRef, useState, type FormEvent } from 'react';
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  FormControl,
  InputLabel,
  MenuItem,
  Select,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import { api, ApiError } from '../../api/client';
import type { AdminBook, Page, RefundMode, RuleSet, RuleSetForm } from './types';
import { booksUrl } from './queries';
import { validateHourlyPrice, validateRuleSet } from './validation';
import '../../styles.css';

function formFromRules(rules: RuleSet): RuleSetForm {
  return {
    cancellationDeadlineMinutes: String(rules.cancellationDeadlineMinutes),
    refundMode: rules.refundMode,
    refundPercent: String(rules.refundPercent),
    refundCompletionHours: String(rules.refundCompletionHours),
  };
}

function money(value: number, currency = 'USD'): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value);
}

export function RulesBooksPage() {
  const [rules, setRules] = useState<RuleSet | null>(null);
  const [form, setForm] = useState<RuleSetForm | null>(null);
  const [books, setBooks] = useState<Page<AdminBook> | null>(null);
  const [bookDrafts, setBookDrafts] = useState<Record<number, string>>({});
  const [bookErrors, setBookErrors] = useState<Record<number, string>>({});
  const [loading, setLoading] = useState(true);
  const [loadingBooks, setLoadingBooks] = useState(false);
  const [savingRules, setSavingRules] = useState(false);
  const [savingBook, setSavingBook] = useState<number | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [ruleErrors, setRuleErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const booksGeneration = useRef(0);
  const moreBooksController = useRef<AbortController | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const requestGeneration = ++booksGeneration.current;
    moreBooksController.current?.abort();
    setLoading(true);
    setLoadingBooks(false);
    setLoadError(null);
    Promise.all([
      api.get<RuleSet | null>('/admin/rules', controller.signal),
      api.get<Page<AdminBook>>(booksUrl(), controller.signal),
    ])
      .then(([currentRules, bookPage]) => {
        if (requestGeneration !== booksGeneration.current) return;
        setRules(currentRules);
        setForm(currentRules ? formFromRules(currentRules) : null);
        setBooks(bookPage);
        if (!currentRules) setLoadError('No current booking policy is configured. Contact the system operator before publishing a new version.');
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted && requestGeneration === booksGeneration.current) setLoadError(cause instanceof Error ? cause.message : 'Rules and books could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted && requestGeneration === booksGeneration.current) setLoading(false);
      });
    return () => {
      controller.abort();
      moreBooksController.current?.abort();
      booksGeneration.current += 1;
    };
  }, [revision]);

  function setRuleValue(update: Partial<RuleSetForm>) {
    setForm((current) => current ? { ...current, ...update } : current);
    setRuleErrors({});
    setMessage(null);
  }

  async function saveRules(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!form) return;
    const errors = validateRuleSet(form);
    if (Object.keys(errors).length) {
      setRuleErrors(errors);
      setMessage('Correct the policy fields before creating a new version.');
      return;
    }
    setSavingRules(true);
    setRuleErrors({});
    setMessage(null);
    try {
      const saved = await api.put<RuleSet>('/admin/rules', {
        cancellationDeadlineMinutes: Number(form.cancellationDeadlineMinutes),
        refundMode: form.refundMode,
        refundPercent: Number(form.refundPercent),
        refundCompletionHours: Number(form.refundCompletionHours),
      });
      setRules(saved);
      setForm(formFromRules(saved));
      setMessage(`Rule version ${saved.version} is now current. Existing bookings keep their original terms.`);
    } catch (cause) {
      if (cause instanceof ApiError) setRuleErrors(Object.fromEntries(Object.entries(cause.errors).map(([field, messages]) => [field, messages.join(', ')])));
      setMessage(cause instanceof Error ? cause.message : 'The rule version could not be saved.');
    } finally {
      setSavingRules(false);
    }
  }

  async function saveBook(book: AdminBook) {
    const value = bookDrafts[book.id] ?? String(book.hourlyPrice);
    const error = validateHourlyPrice(value);
    if (error) {
      setBookErrors((current) => ({ ...current, [book.id]: error }));
      return;
    }
    setSavingBook(book.id);
    setBookErrors((current) => ({ ...current, [book.id]: '' }));
    try {
      const saved = await api.put<AdminBook>(`/admin/books/${book.id}`, { hourlyPrice: Number(value) });
      setBooks((current) => current ? { ...current, items: current.items.map((item) => item.id === saved.id ? saved : item) } : current);
      setBookDrafts((current) => {
        const next = { ...current };
        delete next[book.id];
        return next;
      });
      setMessage(`${saved.title} price updated. Existing bookings keep their captured price.`);
    } catch (cause) {
      if (cause instanceof ApiError) setBookErrors((current) => ({ ...current, [book.id]: cause.errors.hourlyPrice?.join(', ') ?? cause.message }));
      else setBookErrors((current) => ({ ...current, [book.id]: cause instanceof Error ? cause.message : 'Price could not be saved.' }));
    } finally {
      setSavingBook(null);
    }
  }

  async function loadMoreBooks() {
    if (books?.nextSkip == null || loadingBooks) return;
    const requestGeneration = booksGeneration.current;
    const controller = new AbortController();
    moreBooksController.current?.abort();
    moreBooksController.current = controller;
    setLoadingBooks(true);
    setLoadError(null);
    try {
      const next = await api.get<Page<AdminBook>>(booksUrl(books.nextSkip), controller.signal);
      if (requestGeneration !== booksGeneration.current) return;
      setBooks((current) => current ? { ...next, items: [...current.items, ...next.items] } : next);
    } catch (cause) {
      if (!controller.signal.aborted && requestGeneration === booksGeneration.current) setLoadError(cause instanceof Error ? cause.message : 'More books could not be loaded.');
    } finally {
      if (requestGeneration === booksGeneration.current) setLoadingBooks(false);
    }
  }

  if (loading) return <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading rules and books…</Typography></Box>;

  return (
    <Box className="page-width page-content">
      <Stack spacing={0.75} sx={{ mb: 3 }}>
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>ADMINISTRATION</Typography>
        <Typography variant="h1">Rules & books</Typography>
        <Typography color="text.secondary">Publish booking terms and maintain catalog prices.</Typography>
      </Stack>
      {loadError && <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>}>{loadError}</Alert>}
      {message && <Alert severity="info" sx={{ mb: 2 }} onClose={() => setMessage(null)}>{message}</Alert>}

      {rules && form && (
        <Card variant="outlined" className="admin-card">
          <CardContent>
            <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ justifyContent: 'space-between', alignItems: { sm: 'center' }, gap: 1, mb: 1.5 }}>
              <Box><Typography variant="h2">Booking policy</Typography><Typography variant="body2" color="text.secondary">Version {rules.version} · published {new Date(rules.createdAt).toLocaleDateString()}</Typography></Box>
              <Typography variant="caption" color="text.secondary">New bookings only · {rules.currency}</Typography>
            </Stack>
            <Alert severity="info" sx={{ mb: 2 }}>Saving creates a new immutable rule version. Existing bookings retain their captured rules and terms.</Alert>
            <Box component="form" onSubmit={(event) => void saveRules(event)}>
              <Box className="rule-form-grid">
                <TextField
                  type="number"
                  label="Cancellation deadline (minutes)"
                  value={form.cancellationDeadlineMinutes}
                  onChange={(event) => setRuleValue({ cancellationDeadlineMinutes: event.target.value })}
                  error={Boolean(ruleErrors.cancellationDeadlineMinutes)}
                  helperText={ruleErrors.cancellationDeadlineMinutes ?? '0–525600 minutes'}
                  slotProps={{ htmlInput: { min: 0, max: 525600, step: 1 } }}
                  required
                />
                <FormControl>
                  <InputLabel id="refund-mode-label">Refund mode</InputLabel>
                  <Select
                    labelId="refund-mode-label"
                    label="Refund mode"
                    value={form.refundMode}
                    onChange={(event) => setRuleValue({ refundMode: event.target.value as RefundMode })}
                  >
                    <MenuItem value="NoRefund">No refund</MenuItem>
                    <MenuItem value="RefundOnCancellation">Refund on cancellation</MenuItem>
                  </Select>
                </FormControl>
                <TextField
                  type="number"
                  label="Refund percent"
                  value={form.refundPercent}
                  onChange={(event) => setRuleValue({ refundPercent: event.target.value })}
                  error={Boolean(ruleErrors.refundPercent)}
                  helperText={ruleErrors.refundPercent ?? '0–100%'}
                  slotProps={{ htmlInput: { min: 0, max: 100, step: 1 } }}
                  required
                />
                <TextField
                  type="number"
                  label="Refund completion (hours)"
                  value={form.refundCompletionHours}
                  onChange={(event) => setRuleValue({ refundCompletionHours: event.target.value })}
                  error={Boolean(ruleErrors.refundCompletionHours)}
                  helperText={ruleErrors.refundCompletionHours ?? '0–8760 hours'}
                  slotProps={{ htmlInput: { min: 0, max: 8760, step: 1 } }}
                  required
                />
              </Box>
              {ruleErrors.refundMode && <Typography variant="caption" color="error">{ruleErrors.refundMode}</Typography>}
              <Stack direction="row" sx={{ justifyContent: 'flex-end', mt: 2 }}>
                <Button type="submit" variant="contained" disabled={savingRules}>{savingRules ? <CircularProgress size={18} color="inherit" /> : 'Publish new version'}</Button>
              </Stack>
            </Box>
          </CardContent>
        </Card>
      )}

      <Card variant="outlined" className="admin-card" sx={{ mt: 2 }}>
        <CardContent>
          <Stack direction={{ xs: 'column', sm: 'row' }} sx={{ justifyContent: 'space-between', alignItems: { sm: 'center' }, gap: 1.5, mb: 1 }}>
            <Box><Typography variant="h2">Catalog prices</Typography><Typography variant="body2" color="text.secondary">Hourly prices apply to future bookings only.</Typography></Box>
            {books && <Typography variant="caption" color="text.secondary">{books.total} books</Typography>}
          </Stack>
          {!books?.items.length ? (
            <Typography color="text.secondary" sx={{ py: 2 }}>No books are available.</Typography>
          ) : (
            <Stack divider={<Box className="detail-row-divider" />}>
              {books.items.map((book) => (
                <Box key={book.id} className="admin-book-row">
                  <Box className="admin-book-info">
                    <Typography sx={{ fontWeight: 700 }}>{book.title}</Typography>
                    <Typography variant="body2" color="text.secondary">{book.author} · {book.libraryName} · {book.timeZoneId}</Typography>
                  </Box>
                  <TextField
                    size="small"
                    type="number"
                    label="Hourly price"
                    value={bookDrafts[book.id] ?? String(book.hourlyPrice)}
                    onChange={(event) => {
                      setBookDrafts((current) => ({ ...current, [book.id]: event.target.value }));
                      setBookErrors((current) => ({ ...current, [book.id]: '' }));
                    }}
                    error={Boolean(bookErrors[book.id])}
                    helperText={bookErrors[book.id] || `Current ${money(book.hourlyPrice)}`}
                    slotProps={{ htmlInput: { min: 0, step: 0.01 } }}
                    sx={{ width: { xs: '100%', sm: 220 } }}
                  />
                  <Button variant="outlined" disabled={savingBook === book.id || bookDrafts[book.id] === undefined || bookDrafts[book.id] === String(book.hourlyPrice)} onClick={() => void saveBook(book)}>
                    {savingBook === book.id ? <CircularProgress size={18} /> : 'Save price'}
                  </Button>
                </Box>
              ))}
            </Stack>
          )}
          {books?.nextSkip != null && <Stack sx={{ alignItems: 'center', mt: 2 }}><Button variant="outlined" disabled={loadingBooks} onClick={() => void loadMoreBooks()}>{loadingBooks ? <CircularProgress size={18} /> : 'See more books'}</Button></Stack>}
        </CardContent>
      </Card>
    </Box>
  );
}
