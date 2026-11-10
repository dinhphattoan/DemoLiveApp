import { describe, expect, it } from 'vitest';
import { historyPageUrl, parseHistoryStatus } from './query';

describe('history query state', () => {
  it('accepts only supported booking statuses and defaults to All', () => {
    expect(parseHistoryStatus('Returned')).toBe('Returned');
    expect(parseHistoryStatus('Completed')).toBe('All');
    expect(parseHistoryStatus(null)).toBe('All');
  });

  it('requests bounded pages with the URL-selected status', () => {
    expect(historyPageUrl('Cancelled', 30)).toBe('/bookings/mine?status=Cancelled&skip=30&take=30');
  });
});
