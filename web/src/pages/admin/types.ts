export type Page<T> = {
  items: T[];
  total: number;
  skip: number;
  take: number;
  hasMore: boolean;
  nextSkip: number | null;
};

export type TransactionKind = 'InitialGrant' | 'Charge' | 'RefundCompleted';

export type Finance = {
  totalCharges: number;
  totalCompletedRefunds: number;
  net: number;
};

export type LedgerEntry = {
  ledgerId: number;
  kind: TransactionKind;
  amount: number;
  currency: string;
  bookingId: number | null;
  occurrenceDate: string | null;
  createdAt: string;
  description: string;
};

export type RefundMode = 'NoRefund' | 'RefundOnCancellation';

export type RuleSet = {
  version: number;
  cancellationDeadlineMinutes: number;
  refundMode: RefundMode;
  refundPercent: number;
  refundCompletionHours: number;
  currency: string;
  createdAt: string;
};

export type RuleSetForm = {
  cancellationDeadlineMinutes: string;
  refundMode: RefundMode;
  refundPercent: string;
  refundCompletionHours: string;
};

export type AdminBook = {
  id: number;
  title: string;
  author: string;
  version: string;
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  hourlyPrice: number;
  genreIds: number[];
};

export type AdminAccount = {
  id: string;
  email: string;
  name: string;
  role: 'Admin' | 'Community';
};
