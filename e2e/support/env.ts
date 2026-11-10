import { randomBytes, randomUUID } from 'node:crypto';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const e2eRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
export const repoRoot = path.resolve(e2eRoot, '..');

export const demoUsers = ['admin', 'alice', 'bob', 'carol'] as const;
export type DemoUser = (typeof demoUsers)[number];

const databasePattern = /^lb_e2e_[0-9a-f]{32}$/;

function generatedPassword(): string {
  return `E2e!${randomBytes(12).toString('base64url')}aA1`;
}

/**
 * Generates the per-run settings once in the Playwright main process. Workers and
 * web servers inherit them through process.env, so nothing secret is committed.
 */
export function ensureRunEnvironment(): void {
  process.env.E2E_DB_NAME ??= `lb_e2e_${randomUUID().replaceAll('-', '')}`;
  for (const user of demoUsers) {
    process.env[`E2E_DEMO_PASSWORD_${user.toUpperCase()}`] ??= generatedPassword();
  }
}

function port(name: string, fallback: number): number {
  const value = Number(process.env[name] ?? fallback);
  if (!Number.isInteger(value) || value < 1 || value > 65535) throw new Error(`${name} must be a TCP port.`);
  return value;
}

export const apiPort = port('E2E_API_PORT', 5087);
export const webPort = port('E2E_WEB_PORT', 5177);
export const apiUrl = `http://localhost:${apiPort}`;
export const webUrl = `http://localhost:${webPort}`;

/** Testing-clock start: a fixed Monday 10:00 in Asia/Ho_Chi_Minh, after any real-time demo seed. */
export const clockStart = process.env.E2E_CLOCK_START ?? '2028-01-03T03:00:00Z';

export function databaseName(): string {
  const name = process.env.E2E_DB_NAME ?? '';
  if (!databasePattern.test(name)) throw new Error('E2E_DB_NAME must be an lb_e2e_<32 hex> database name.');
  return name;
}

export function demoPassword(user: DemoUser): string {
  const value = process.env[`E2E_DEMO_PASSWORD_${user.toUpperCase()}`];
  if (!value) throw new Error(`The generated demo password for ${user} is missing.`);
  return value;
}

export function adminConnectionString(): string {
  const value = process.env.ConnectionStrings__TestAdmin;
  if (!value?.trim()) {
    throw new Error('Set ConnectionStrings__TestAdmin to a PostgreSQL maintenance connection string (process env only).');
  }
  return value;
}
