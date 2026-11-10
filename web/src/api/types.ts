export type ApiProblem = {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
  conflicts?: Conflict[];
  dates?: DeadlineDate[];
  current?: unknown;
  [key: string]: unknown;
};

export type Conflict = {
  bookId: number;
  bookTitle: string;
  date: string;
  startTime: string;
  endTime: string;
  otherReferenceNumber: string;
  otherUserName: string | null;
};

export type DeadlineDate = {
  bookId?: number;
  bookTitle?: string;
  date: string;
  startTime?: string;
  endTime?: string;
  deadlineUtc?: string;
};

export type Page<T> = {
  items: T[];
  total: number;
  skip: number;
  take: number;
  hasMore: boolean;
  nextSkip: number | null;
};
