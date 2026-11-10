import type { FullConfig } from '@playwright/test';
import { clockStart } from './support/env.ts';
import { readClock, setClock } from './support/api.ts';

export default async function globalSetup(_config: FullConfig): Promise<void> {
  if (Date.parse(await readClock()) < Date.parse(clockStart)) await setClock({ now: clockStart });
}
