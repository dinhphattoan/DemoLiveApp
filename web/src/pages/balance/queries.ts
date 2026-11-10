import type { RefundFilter, RefundOrder } from './types';

export function chargesUrl(skip = 0, take = 30): string {
  return `/balance/charges?skip=${skip}&take=${take}`;
}

export function refundsUrl(
  status: RefundFilter,
  order: RefundOrder,
  skip = 0,
  take = 30,
): string {
  const query = new URLSearchParams({ status, order, skip: String(skip), take: String(take) });
  return `/balance/refunds?${query}`;
}

export function refundDetailUrl(bookingId: number, date: string): string {
  return `/balance/refunds/${bookingId}/${encodeURIComponent(date)}`;
}
