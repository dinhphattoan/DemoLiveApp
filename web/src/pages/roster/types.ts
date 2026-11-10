export type Branch = {
  id: number;
  name: string;
  facilities: string[];
  libraryIds: number[];
};

export type Library = {
  id: number;
  name: string;
  timeZoneId: string;
  nowLocal: string;
  branchIds: number[];
};

export type Genre = {
  id: number;
  name: string;
  category: string;
  code: number;
  color: number;
};

export type RosterEntry = {
  bookingId: number;
  referenceNumber: string;
  date: string;
  startTime: string;
  endTime: string;
  isMine: boolean;
  ownerName: string | null;
  state: 'Upcoming' | 'InProgress' | 'Returned';
};

export type RosterBook = {
  bookId: number;
  title: string;
  genreIds: number[];
  entries: RosterEntry[];
};

export type LibrarySection = {
  libraryId: number;
  libraryName: string;
  timeZoneId: string;
  totalBooks: number;
  hasMore: boolean;
  books: RosterBook[];
};

export type RosterResponse = { sections: LibrarySection[] };
