export type Page<T> = {
  items: T[];
  total: number;
  skip: number;
  take: number;
  hasMore: boolean;
  nextSkip: number | null;
};

export type Charge = {
  ledgerId: number;
  bookingId: number;
  currentBookingId: number;
  referenceNumber: string;
  occurrenceDate: string;
  amount: number;
  createdAt: string;
};

export type RefundStatus = 'InProgress' | 'Completed';

export type Refund = {
  bookingId: number;
  referenceNumber: string;
  occurrenceDate: string;
  amount: number;
  chargeAmount: number;
  percent: number;
  requestedAt: string;
  completesAt: string;
  completedAt: string | null;
  status: RefundStatus;
};

export type Balance = {
  balance: number;
  currency: string;
  recentCharges: Charge[];
  refundsInProgress: Refund[];
  chargeCount: number;
  refundInProgressCount: number;
};

export type RefundDetail = Omit<Refund, 'bookingId' | 'referenceNumber' | 'occurrenceDate'> & {
  booking: { id: number; referenceNumber: string };
};

export type RefundFilter = 'All' | RefundStatus;
export type RefundOrder = 'completesAsc' | 'completesDesc' | 'requestedDesc';
