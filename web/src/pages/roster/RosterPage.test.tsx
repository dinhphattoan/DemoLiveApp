// @vitest-environment jsdom
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, it, vi } from 'vitest';
import { createMemoryRouter, MemoryRouter, RouterProvider, useLocation, useNavigate, useParams } from 'react-router-dom';
import { api } from '../../api/client';
import { RosterLayout, RosterPage } from './RosterPage';
import { BookingDetailRoute } from '../../features/booking-detail/BookingDetailRoute';
import type { LibrarySection } from './types';

vi.mock('../../api/client', () => ({ api: { get: vi.fn() } }));
vi.mock('../../features/booking-detail/BookingDetailPanel', () => ({
  BookingDetailPanel: function DetailPanel() {
    const navigate = useNavigate();
    const { search } = useLocation();
    const { bookingId } = useParams();
    return (
      <div role="dialog" aria-label={`Booking ${bookingId}`}>
        <button onClick={() => navigate(`/roster/bookings/8${search}`)}>Next booking</button>
        <button onClick={() => navigate(`/roster${search}`)}>Close details</button>
      </div>
    );
  },
}));
afterEach(cleanup);

function Location() {
  const location = useLocation();
  return <output aria-label="Current location">{location.pathname}{location.search}</output>;
}

function mockRoster(section: LibrarySection) {
  vi.mocked(api.get).mockImplementation(async (path) => {
    if (path === '/branches') return [
      { id: 2, name: 'Original branch', facilities: [], libraryIds: [1] },
      { id: 3, name: 'Other branch', facilities: [], libraryIds: [1] },
    ];
    if (path === '/genres') return [];
    if (path === '/libraries') return [{ id: 1, name: 'Central', branchIds: [2, 3], timeZoneId: 'UTC', nowLocal: '2026-11-12T12:00:00' }];
    if (path.startsWith('/roster/libraries/1?')) return section;
    if (path.startsWith('/roster?')) return { sections: [section] };
    throw new Error(`Unexpected request ${path}`);
  });
}

it('opens a book calendar from its row and preserves calendar context when opening details', async () => {
  const section: LibrarySection = {
    libraryId: 1, libraryName: 'Central', timeZoneId: 'UTC', totalBooks: 1, hasMore: false,
    books: [{
      bookId: 35, title: 'Shared Horizons', genreIds: [], entries: [{
        bookingId: 7, referenceNumber: 'BK2026111000001', date: '2026-11-14',
        startTime: '09:00:00', endTime: '10:00:00', isMine: true, ownerName: null, state: 'Upcoming',
      }],
    }],
  };
  mockRoster(section);
  render(
    <MemoryRouter initialEntries={['/roster?from=2026-11-14&to=2026-11-20']}>
      <RosterPage /><Location />
    </MemoryRouter>,
  );
  const title = await screen.findByRole('button', { name: 'Open calendar for Shared Horizons' });
  await userEvent.click(title);
  await screen.findByRole('grid');
  await userEvent.type(screen.getByRole('textbox', { name: 'Reference number' }), 'BK2026111000001');
  const filteredTitle = await screen.findByRole('button', { name: 'Open calendar for Shared Horizons' });
  expect(screen.getByLabelText('Current location').textContent).toContain('ref=BK2026111000001');
  expect(screen.getByLabelText('Current location').textContent).not.toContain('calendarBook');
  await userEvent.click(filteredTitle);
  const grid = await screen.findByRole('grid');
  await userEvent.click(within(grid).getByRole('gridcell', { name: '2026-11-15' }));
  expect(within(screen.getByRole('complementary')).getByText('No bookings on this date.')).toBeTruthy();
  await userEvent.click(within(grid).getByRole('gridcell', { name: '2026-11-14' }));
  expect(within(screen.getByRole('complementary')).getByRole('button', { name: /09:00-10:00/ })).toBeTruthy();
  await userEvent.click(within(grid).getByRole('button', { name: /09:00-10:00/ }));
  const location = screen.getByLabelText('Current location').textContent ?? '';
  expect(location).toContain('/roster/bookings/7?');
  expect(location).toContain('calendarBook=35');
  expect(location).toContain('calendarLibrary=1');
  expect(location).toContain('calendarDate=2026-11-14');
});

it.each([false, true])('preserves the mounted roster and calendar when opening, switching and closing details (calendar: %s)', async (calendarOpen) => {
  mockRoster({
    libraryId: 1, libraryName: 'Central', timeZoneId: 'UTC', totalBooks: 1, hasMore: false,
    books: [{
      bookId: 35, title: 'Shared Horizons', genreIds: [], entries: [{
        bookingId: 7, referenceNumber: 'BK-7', date: '2026-11-14', startTime: '09:00:00',
        endTime: '10:00:00', isMine: true, ownerName: null, state: 'Upcoming',
      }],
    }],
  });
  const search = '?from=2026-11-14&to=2026-11-20' +
    (calendarOpen ? '&calendarLibrary=1&calendarBook=35&calendarDate=2026-11-14' : '');
  const router = createMemoryRouter([{
    path: '/roster',
    element: <RosterLayout />,
    children: [{ path: 'bookings/:bookingId', element: <BookingDetailRoute /> }],
  }], { initialEntries: [`/roster${search}`] });
  render(<RouterProvider router={router} />);
  const background = calendarOpen
    ? await screen.findByRole('grid')
    : await screen.findByRole('button', { name: 'Open calendar for Shared Horizons' });
  const booking = calendarOpen
    ? within(background).getByRole('button', { name: /BK-7/ })
    : screen.getByRole('button', { name: /^BK-7/ });
  const requestCount = vi.mocked(api.get).mock.calls.length;
  background.scrollTop = 90;
  await userEvent.click(booking);
  expect(screen.getByRole('dialog', { name: 'Booking 7' })).toBeTruthy();
  await userEvent.click(screen.getByRole('button', { name: 'Next booking' }));
  expect(screen.getByRole('dialog', { name: 'Booking 8' })).toBeTruthy();
  await userEvent.click(screen.getByRole('button', { name: 'Close details' }));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(calendarOpen
    ? screen.getByRole('grid')
    : screen.getByRole('button', { name: 'Open calendar for Shared Horizons' })).toBe(background);
  expect(background.scrollTop).toBe(90);
  expect(vi.mocked(api.get).mock.calls.length).toBe(requestCount);
  expect(router.state.location.search).toBe(search);
});

it.each([6, 8])('shows up to six of %i list bookings and opens overflow on its first hidden date', async (count) => {
  const entries = Array.from({ length: count }, (_, index) => ({
    bookingId: index + 1, referenceNumber: `BK-${index}`, date: `2026-11-${String(index + 14).padStart(2, '0')}`,
    startTime: '09:00:00', endTime: '10:00:00', isMine: true, ownerName: null, state: 'Upcoming' as const,
  }));
  mockRoster({
    libraryId: 1, libraryName: 'Central', timeZoneId: 'UTC', totalBooks: 1, hasMore: false,
    books: [{ bookId: 35, title: 'Shared Horizons', genreIds: [], entries }],
  });

  render(
    <MemoryRouter initialEntries={['/roster?branch=2&from=2026-11-14&to=2026-11-21']}>
      <RosterPage /><Location />
    </MemoryRouter>,
  );
  await screen.findByRole('button', { name: 'Open calendar for Shared Horizons' });
  expect(screen.getAllByRole('button', { name: /^BK-/ })).toHaveLength(6);
  expect(screen.queryByRole('button', { name: /^BK-6/ })).toBeNull();
  if (count > 6) {
    const more = screen.getByRole('button', { name: `View ${count - 6} more bookings for Shared Horizons` });
    expect(more.textContent).toBe(`+${count - 6} more`);
    await userEvent.click(more);
    const agenda = await screen.findByRole('complementary');
    expect(within(agenda).getByRole('button', { name: /BK-6/ })).toBeTruthy();
    expect(screen.getByLabelText('Current location').textContent).toContain('calendarDate=2026-11-20');
    const breadcrumb = screen.getByRole('navigation', { name: 'Book location' });
    expect(within(breadcrumb).queryByRole('button', { name: 'Other branch' })).toBeNull();
    await userEvent.click(within(breadcrumb).getByRole('button', { name: 'Original branch' }));
    await screen.findByRole('button', { name: 'Open calendar for Shared Horizons' });
    expect(screen.getByLabelText('Current location').textContent).toContain('branch=2');
    expect(screen.getByLabelText('Current location').textContent).not.toContain('calendarBook');
  } else {
    expect(screen.queryByRole('button', { name: /more bookings/ })).toBeNull();
  }
});
