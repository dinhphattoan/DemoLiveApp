import { describe, expect, it } from 'vitest';
import { chargesUrl, refundDetailUrl, refundsUrl } from './queries';

describe('balance API queries', () => {
  it('uses server-supported paging and refund order/filter values', () => {
    expect(chargesUrl(30)).toBe('/balance/charges?skip=30&take=30');
    expect(refundsUrl('InProgress', 'requestedDesc')).toBe('/balance/refunds?status=InProgress&order=requestedDesc&skip=0&take=30');
  });

  it('requests a refund by its booking and occurrence date', () => {
    expect(refundDetailUrl(17, '2026-11-20')).toBe('/balance/refunds/17/2026-11-20');
  });
});
