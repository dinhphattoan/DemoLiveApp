import { useEffect, useMemo, useState, type FormEvent } from 'react';
import {
  Alert,
  Autocomplete,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import { SaveOutlined } from '@mui/icons-material';
import { ApiError, api } from '../../api/client';
import type { Branch, Genre } from '../roster/types';
import type { Profile } from './types';
import { validateProfile } from './validation';
import '../../styles.css';

type BranchDto = Pick<Branch, 'id' | 'name'>;

function formattedDate(value: string): string {
  return new Date(value).toLocaleDateString(undefined, { dateStyle: 'medium' });
}

function formattedInstant(value: string): string {
  return new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

function ReadonlyCell({ label, value }: { label: string; value: string }) {
  return (
    <Box className="profile-cell">
      <Typography variant="caption" color="text.secondary">{label}</Typography>
      <Typography>{value || '—'}</Typography>
    </Box>
  );
}

export function ProfilePage() {
  const [profile, setProfile] = useState<Profile | null>(null);
  const [branches, setBranches] = useState<BranchDto[]>([]);
  const [genres, setGenres] = useState<Genre[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ type: 'success' | 'error'; text: string } | null>(null);
  const [revision, setRevision] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setLoadError(null);
    Promise.all([
      api.get<Profile>('/profile', controller.signal),
      api.get<BranchDto[]>('/branches', controller.signal),
      api.get<Genre[]>('/genres', controller.signal),
    ])
      .then(([current, branchList, genreList]) => {
        setProfile(current);
        setBranches(branchList);
        setGenres(genreList);
      })
      .catch((cause: unknown) => {
        if (!controller.signal.aborted) setLoadError(cause instanceof Error ? cause.message : 'Your profile could not be loaded.');
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [revision]);

  const selectedGenres = useMemo(
    () => genres.filter((genre) => profile?.favoriteGenreIds.includes(genre.id)),
    [genres, profile?.favoriteGenreIds],
  );

  function updateProfile(update: Partial<Profile>) {
    setProfile((current) => current ? { ...current, ...update } : current);
    setFieldErrors({});
    setMessage(null);
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!profile) return;
    const localErrors = validateProfile(profile);
    if (Object.keys(localErrors).length) {
      setFieldErrors(localErrors);
      setMessage({ type: 'error', text: 'Correct the highlighted fields before saving.' });
      return;
    }

    setSaving(true);
    setFieldErrors({});
    setMessage(null);
    try {
      const saved = await api.put<Profile>('/profile', {
        name: profile.name.trim(),
        dateOfBirth: profile.dateOfBirth,
        bio: profile.bio,
        branchId: profile.branchId,
        favoriteGenreIds: profile.favoriteGenreIds,
      });
      setProfile(saved);
      setMessage({ type: 'success', text: 'Your profile has been saved.' });
    } catch (cause) {
      if (cause instanceof ApiError) {
        setFieldErrors(Object.fromEntries(Object.entries(cause.errors).map(([field, messages]) => [field, messages.join(', ')])));
      }
      setMessage({ type: 'error', text: cause instanceof Error ? cause.message : 'Your profile could not be saved.' });
    } finally {
      setSaving(false);
    }
  }

  if (loading) {
    return <Box className="center-state"><CircularProgress /><Typography color="text.secondary">Loading your profile…</Typography></Box>;
  }

  return (
    <Box className="page-width page-content">
      <Stack spacing={0.75} sx={{ mb: 3 }}>
        <Typography variant="overline" color="primary.main" sx={{ fontWeight: 700 }}>ACCOUNT</Typography>
        <Typography variant="h1">Your profile</Typography>
        <Typography color="text.secondary">Manage your library preferences and personal details.</Typography>
      </Stack>
      {loadError && (
        <Alert severity="error" sx={{ mb: 2 }} action={<Button color="inherit" onClick={() => setRevision((value) => value + 1)}>Retry</Button>}>
          {loadError}
        </Alert>
      )}
      {profile && (
        <Box component="form" onSubmit={(event) => void save(event)}>
          <Card variant="outlined" className="profile-card">
            <CardContent>
              <Box className="profile-grid">
                <Box className="profile-cell">
                  <Typography variant="caption" color="text.secondary">Name</Typography>
                  <TextField
                    value={profile.name}
                    onChange={(event) => updateProfile({ name: event.target.value })}
                    error={Boolean(fieldErrors.name)}
                    helperText={fieldErrors.name}
                    size="small"
                    fullWidth
                    required
                    slotProps={{ htmlInput: { maxLength: 100, 'aria-label': 'Name' } }}
                  />
                </Box>
                <ReadonlyCell label="Email · read only" value={profile.email} />
                <Box className="profile-cell">
                  <Typography variant="caption" color="text.secondary">Date of birth</Typography>
                  <TextField
                    type="date"
                    value={profile.dateOfBirth}
                    onChange={(event) => updateProfile({ dateOfBirth: event.target.value })}
                    error={Boolean(fieldErrors.dateOfBirth)}
                    helperText={fieldErrors.dateOfBirth}
                    size="small"
                    fullWidth
                    required
                    slotProps={{ inputLabel: { shrink: true }, htmlInput: { max: new Date().toISOString().slice(0, 10), 'aria-label': 'Date of birth' } }}
                  />
                </Box>
                <ReadonlyCell label="Age · read only" value={`${profile.age} years`} />
                <Box className="profile-cell profile-span">
                  <Typography variant="caption" color="text.secondary">Bio</Typography>
                  <TextField
                    value={profile.bio ?? ''}
                    onChange={(event) => updateProfile({ bio: event.target.value || null })}
                    error={Boolean(fieldErrors.bio)}
                    helperText={fieldErrors.bio}
                    size="small"
                    multiline
                    minRows={2}
                    fullWidth
                    slotProps={{ htmlInput: { maxLength: 500, 'aria-label': 'Bio' } }}
                  />
                </Box>
                <Box className="profile-cell">
                  <Typography variant="caption" color="text.secondary">Preferred branch</Typography>
                  <TextField
                    select
                    size="small"
                    fullWidth
                    label="Preferred branch"
                    value={profile.branchId ?? ''}
                    onChange={(event) => updateProfile({ branchId: event.target.value === '' ? null : Number(event.target.value) })}
                    error={Boolean(fieldErrors.branchId)}
                    helperText={fieldErrors.branchId}
                  >
                    <MenuItem value="">No preference</MenuItem>
                    {branches.map((branch) => <MenuItem key={branch.id} value={branch.id}>{branch.name}</MenuItem>)}
                  </TextField>
                </Box>
                <Box className="profile-cell">
                  <Typography variant="caption" color="text.secondary">Favorite genres</Typography>
                  <Autocomplete
                    multiple
                    options={genres}
                    value={selectedGenres}
                    onChange={(_, selected) => updateProfile({ favoriteGenreIds: selected.map((genre) => genre.id) })}
                    getOptionLabel={(genre) => genre.name}
                    isOptionEqualToValue={(genre, value) => genre.id === value.id}
                    renderInput={(params) => <TextField {...params} size="small" label="Favorite genres" error={Boolean(fieldErrors.favoriteGenreIds)} helperText={fieldErrors.favoriteGenreIds} />}
                    fullWidth
                  />
                </Box>
                <ReadonlyCell label="Member since · read only" value={formattedDate(profile.createdAt)} />
                <ReadonlyCell label="Last updated · read only" value={formattedInstant(profile.updatedAt)} />
              </Box>
              {message && <Alert severity={message.type} sx={{ mt: 2 }}>{message.text}</Alert>}
              <Stack direction="row" sx={{ justifyContent: 'flex-end', mt: 2 }}>
                <Button type="submit" variant="contained" startIcon={saving ? <CircularProgress size={16} color="inherit" /> : <SaveOutlined />} disabled={saving || Boolean(loadError)}>
                  {saving ? 'Saving…' : 'Save profile'}
                </Button>
              </Stack>
            </CardContent>
          </Card>
        </Box>
      )}
    </Box>
  );
}
