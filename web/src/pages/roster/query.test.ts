import { describe, expect, it } from 'vitest';
import { apiRosterQuery, parseRosterFilters, updateRosterQuery } from './query';

describe('roster query-string state', () => {
  it('coalesces repeated IDs while preserving groups and date window', () => {
    const filters = parseRosterFilters(
      new URLSearchParams('branch=2&branch=1&branch=2&library=4&genre=7&genre=9&ref=BK2026&from=2026-11-10&to=2026-11-16'),
    );
    expect(filters).toEqual({
      branches: [2, 1],
      libraries: [4],
      genres: [7, 9],
      ref: 'BK2026',
      from: '2026-11-10',
      to: '2026-11-16',
    });
  });

  it('maps visible filter state to the server repeated-ID protocol and paging', () => {
    const query = apiRosterQuery({
      branches: [2, 1],
      libraries: [4],
      genres: [7, 9],
      ref: 'BK2026',
      from: '2026-11-10',
      to: '2026-11-16',
    }, 30);
    expect(query.getAll('branchIds')).toEqual(['2', '1']);
    expect(query.getAll('libraryIds')).toEqual(['4']);
    expect(query.getAll('genreIds')).toEqual(['7', '9']);
    expect(query.get('ref')).toBe('BK2026');
    expect(query.get('skip')).toBe('30');
    expect(query.get('take')).toBe('30');
  });

  it('updates only roster-owned parameters and removes blank reference values', () => {
    const updated = updateRosterQuery(
      new URLSearchParams('tab=mine&branch=1&ref=OLD'),
      { branches: [3], libraries: [5], genres: [], ref: '  ', from: '2026-11-10', to: '2026-11-16' },
    );
    expect(updated.get('tab')).toBe('mine');
    expect(updated.getAll('branch')).toEqual(['3']);
    expect(updated.getAll('library')).toEqual(['5']);
    expect(updated.has('ref')).toBe(false);
  });
});
