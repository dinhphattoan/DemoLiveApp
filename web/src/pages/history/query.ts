export type HistoryStatus = 'Active' | 'Cancelled' | 'Returned' | 'All';

const statuses = new Set<HistoryStatus>(['Active', 'Cancelled', 'Returned', 'All']);

export function parseHistoryStatus(value: string | null): HistoryStatus {
  return statuses.has(value as HistoryStatus) ? value as HistoryStatus : 'All';
}

export function historyPageUrl(status: HistoryStatus, skip: number, take = 30): string {
  const query = new URLSearchParams({ status, skip: String(skip), take: String(take) });
  return `/bookings/mine?${query}`;
}
