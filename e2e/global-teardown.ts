import { dropDatabase } from './support/database.ts';
import { databaseName } from './support/env.ts';

export default async function globalTeardown(): Promise<void> {
  await dropDatabase();
  console.log(`[e2e] dropped ${databaseName()}`);
}
