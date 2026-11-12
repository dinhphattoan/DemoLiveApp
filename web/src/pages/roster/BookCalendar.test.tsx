// @vitest-environment jsdom
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { api } from '../../api/client';
import { BookCalendar } from './BookCalendar';
import type { LibrarySection, RosterEntry } from './types';

vi.mock('../../api/client', () => ({ api: { get: vi.fn() } }));

const early: RosterEntry = {
  bookingId: 12, referenceNumber: 'BK2026111000001', date: '2026-11-14',
  startTime: '09:00:00', endTime: '10:00:00', isMine: true, ownerName: null, state: 'Upcoming',
};
const late: RosterEntry = { ...early, bookingId: 13, referenceNumber: 'BK2026111000002', startTime: '14:00:00', endTime: '15:00:00' };
const section: LibrarySection = {
  libraryId: 1, libraryName: 'Central', timeZoneId: 'UTC', totalBooks: 1, hasMore: false,
  books: [{ bookId: 35, title: 'Book 35', genreIds: [], entries: [late, early] }],
};

function props() {
  return {
    libraryId: 1, bookId: 35, date: '2026-11-14', today: '2026-11-12', refreshVersion: 0,
    branches: [{ id: 2, name: 'City branch', facilities: [], libraryIds: [1] }],
    onBranch: vi.fn(), onLibrary: vi.fn(), onDate: vi.fn(), onClose: vi.fn(), onBooking: vi.fn(),
  };
}

beforeEach(() => {
  vi.mocked(api.get).mockReset();
  vi.mocked(api.get).mockResolvedValue(section);
});
afterEach(cleanup);

describe('book calendar', () => {
  it.each([3, 5])('caps a date with %i bookings at three spans and keeps its complete agenda accessible', async (count) => {
    const entries = Array.from({ length: count }, (_, index) => ({
      ...early, bookingId: index + 20, referenceNumber: `BK-${index}`,
      startTime: `${String(index + 8).padStart(2, '0')}:00:00`,
      endTime: `${String(index + 9).padStart(2, '0')}:00:00`,
    }));
    vi.mocked(api.get).mockResolvedValue({
      ...section, books: [{ ...section.books[0], entries: entries.toReversed() }],
    });
    const callbacks = props();
    const { rerender } = render(<BookCalendar {...callbacks} date="2026-11-13" />);
    const cell = within(await screen.findByRole('grid')).getByRole('gridcell', { name: early.date });
    const buttons = within(cell).getAllByRole('button');
    expect(buttons.filter((button) => button.tagName === 'SPAN').map((button) => button.textContent))
      .toEqual(['08:00-09:00 BK-0', '09:00-10:00 BK-1', '10:00-11:00 BK-2']);
    if (count > 3) {
      const more = within(cell).getByRole('button', { name: `View all ${count} bookings on ${early.date}` });
      expect(more.textContent).toBe(`+${count - 3} more`);
      more.focus();
      await userEvent.keyboard('{Enter}');
      expect(callbacks.onDate).toHaveBeenCalledExactlyOnceWith(early.date);
      expect(callbacks.onBooking).not.toHaveBeenCalled();
    } else {
      expect(within(cell).queryByText(/more/)).toBeNull();
    }
    rerender(<BookCalendar {...callbacks} />);
    expect(within(screen.getByRole('complementary')).getAllByRole('button')).toHaveLength(count);
  });

  it('navigates through the branch and library breadcrumb and offers the back action first', async () => {
    const callbacks = props();
    render(<BookCalendar {...callbacks} />);
    await screen.findByRole('grid');
    const breadcrumb = screen.getByRole('navigation', { name: 'Book location' });
    expect(within(breadcrumb).getByRole('heading', { name: 'Book 35' }).getAttribute('aria-current')).toBe('page');
    expect(screen.getAllByRole('button')[0]).toBe(screen.getByRole('button', { name: 'Back to book list' }));
    await userEvent.click(within(breadcrumb).getByRole('button', { name: 'City branch' }));
    expect(callbacks.onBranch).toHaveBeenCalledWith(2);
    await userEvent.click(within(breadcrumb).getByRole('button', { name: 'Central' }));
    expect(callbacks.onLibrary).toHaveBeenCalledOnce();
    await userEvent.click(screen.getByRole('button', { name: 'Back to book list' }));
    expect(callbacks.onClose).toHaveBeenCalledOnce();
  });

  it('loads the entire selected book month and orders the date agenda by time', async () => {
    const callbacks = props();
    render(<BookCalendar {...callbacks} />);
    const grid = await screen.findByRole('grid');
    expect(api.get).toHaveBeenCalledWith(
      '/roster/libraries/1?bookId=35&from=2026-11-01&to=2026-11-30', expect.any(AbortSignal),
    );
    const cell = within(grid).getByRole('gridcell', { name: '2026-11-14' });
    expect(within(cell).getAllByRole('button').map((item) => item.textContent)).toEqual([
      '09:00-10:00 BK2026111000001', '14:00-15:00 BK2026111000002',
    ]);
    expect(within(screen.getByRole('complementary')).getAllByRole('button').map((item) => item.textContent))
      .toEqual(['09:00-10:00 BK2026111000001', '14:00-15:00 BK2026111000002']);
    await userEvent.click(within(grid).getByRole('gridcell', { name: '2026-11-15' }));
    expect(callbacks.onDate).toHaveBeenCalledWith('2026-11-15');
  });

  it('opens booking details from spans without selecting the parent date, including by keyboard', async () => {
    const callbacks = props();
    render(<BookCalendar {...callbacks} />);
    const grid = await screen.findByRole('grid');
    const span = within(grid).getByRole('button', { name: /09:00-10:00/ });
    expect(span.tagName).toBe('SPAN');
    await userEvent.click(span);
    expect(callbacks.onBooking).toHaveBeenCalledWith(early);
    expect(callbacks.onDate).not.toHaveBeenCalled();
    span.focus();
    await userEvent.keyboard('{Enter}');
    expect(callbacks.onBooking).toHaveBeenCalledTimes(2);
    expect(callbacks.onDate).not.toHaveBeenCalled();
  });

  it('navigates months and today and loads leap-year bounds instead of the roster window', async () => {
    const callbacks = props();
    const { rerender } = render(<BookCalendar {...callbacks} date="2028-02-14" />);
    await screen.findByRole('grid');
    expect(api.get).toHaveBeenCalledWith(
      '/roster/libraries/1?bookId=35&from=2028-02-01&to=2028-02-29', expect.any(AbortSignal),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Next month' }));
    expect(callbacks.onDate).toHaveBeenLastCalledWith('2028-03-01');
    await userEvent.click(screen.getByRole('button', { name: 'Previous month' }));
    expect(callbacks.onDate).toHaveBeenLastCalledWith('2028-01-01');
    await userEvent.click(screen.getByRole('button', { name: 'Today' }));
    expect(callbacks.onDate).toHaveBeenLastCalledWith('2026-11-12');
    rerender(<BookCalendar {...callbacks} date="2026-11-15" />);
    await screen.findByRole('grid');
    expect(within(screen.getByRole('complementary')).getByText('No bookings on this date.')).toBeTruthy();
  });

  it('surfaces failed requests and retries without showing an empty success state', async () => {
    vi.mocked(api.get).mockRejectedValueOnce(new Error('Calendar unavailable'));
    render(<BookCalendar {...props()} />);
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'Calendar unavailableRetry');
    expect(screen.queryByText('No bookings on this date.')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await waitFor(() => expect(screen.getByRole('grid')).toBeTruthy());
  });
});
