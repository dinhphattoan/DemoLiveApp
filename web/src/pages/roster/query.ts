export type RosterFilters = {
  branches: number[];
  libraries: number[];
  genres: number[];
  ref: string;
  from: string;
  to: string;
};

export function selectedIds(params: URLSearchParams, key: string): number[] {
  return [...new Set(params.getAll(key).map(Number).filter((value) => Number.isInteger(value) && value > 0))];
}

export function parseRosterFilters(params: URLSearchParams): RosterFilters {
  return {
    branches: selectedIds(params, 'branch'),
    libraries: selectedIds(params, 'library'),
    genres: selectedIds(params, 'genre'),
    ref: params.get('ref') ?? '',
    from: params.get('from') ?? '',
    to: params.get('to') ?? '',
  };
}

export function apiRosterQuery(filters: RosterFilters, skip = 0): URLSearchParams {
  const query = new URLSearchParams();
  for (const id of filters.branches) query.append('branchIds', String(id));
  for (const id of filters.libraries) query.append('libraryIds', String(id));
  for (const id of filters.genres) query.append('genreIds', String(id));
  if (filters.ref.trim()) query.set('ref', filters.ref.trim());
  if (filters.from && filters.to) {
    query.set('from', filters.from);
    query.set('to', filters.to);
  }
  query.set('skip', String(skip));
  query.set('take', '30');
  return query;
}

export function updateRosterQuery(current: URLSearchParams, filters: RosterFilters): URLSearchParams {
  const query = new URLSearchParams(current);
  for (const key of ['branch', 'library', 'genre', 'ref', 'from', 'to']) query.delete(key);
  for (const id of filters.branches) query.append('branch', String(id));
  for (const id of filters.libraries) query.append('library', String(id));
  for (const id of filters.genres) query.append('genre', String(id));
  if (filters.ref.trim()) query.set('ref', filters.ref.trim());
  if (filters.from) query.set('from', filters.from);
  if (filters.to) query.set('to', filters.to);
  return query;
}
