// @vitest-environment jsdom
import { render, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { ConflictModal } from './ConflictModal';

describe('booking conflict dialog', () => {
  it('lists every booking conflict and offers only the acknowledgement action', () => {
    render(
      <ConflictModal
        open
        variant="clash"
        conflicts={[
          { bookId: 1, bookTitle: 'Book One', date: '2026-11-20', startTime: '14:00', endTime: '15:00', otherReferenceNumber: 'BK-1', otherUserName: 'Alex' },
          { bookId: 2, bookTitle: 'Book Two', date: '2026-11-21', startTime: '16:00', endTime: '17:00', otherReferenceNumber: 'BK-2', otherUserName: null },
        ]}
        onClose={vi.fn()}
      />,
    );
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/Nothing was saved/)).toBeTruthy();
    expect(within(dialog).getByText(/BK-1 · Alex/)).toBeTruthy();
    expect(within(dialog).getByText(/BK-2/)).toBeTruthy();
    expect(within(dialog).getAllByRole('button')).toHaveLength(1);
    expect(within(dialog).getByRole('button', { name: 'OK' })).toBeTruthy();
  });

  it('shows all deadline dates and details', () => {
    render(
      <ConflictModal
        open
        variant="deadline"
        dates={[
          { bookId: 1, bookTitle: 'Book One', date: '2026-11-20', startTime: '14:00', endTime: '15:00', deadlineUtc: '2026-11-19T10:00:00Z' },
          { bookId: 2, bookTitle: 'Book Two', date: '2026-11-21' },
        ]}
        onClose={vi.fn()}
      />,
    );
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/Book One · 2026-11-20/)).toBeTruthy();
    expect(within(dialog).getByText(/Book Two · 2026-11-21/)).toBeTruthy();
    expect(within(dialog).getByRole('button', { name: 'OK' })).toBeTruthy();
  });
});
