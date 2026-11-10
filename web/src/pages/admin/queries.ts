import type { TransactionKind } from './types';

export type TransactionFilter = TransactionKind | 'All';

export function transactionsUrl(kind: TransactionFilter, skip = 0, take = 30): string {
  const query = new URLSearchParams({ skip: String(skip), take: String(take) });
  if (kind !== 'All') query.set('kind', kind);
  return `/admin/finance/transactions?${query}`;
}

export function booksUrl(skip = 0, take = 30): string {
  return `/admin/books?skip=${skip}&take=${take}`;
}

export function accountsUrl(search: string, skip = 0, take = 30): string {
  const query = new URLSearchParams({ skip: String(skip), take: String(take) });
  if (search.trim()) query.set('search', search.trim());
  return `/admin/accounts?${query}`;
}
