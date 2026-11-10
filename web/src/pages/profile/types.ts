import type { Branch, Genre } from '../roster/types';

export type Profile = {
  name: string;
  email: string;
  age: number;
  dateOfBirth: string;
  bio: string | null;
  branchId: number | null;
  favoriteGenreIds: number[];
  favoriteGenres: Genre[];
  createdAt: string;
  updatedAt: string;
};

export type ProfileReferences = {
  branches: Pick<Branch, 'id' | 'name'>[];
  genres: Genre[];
};
