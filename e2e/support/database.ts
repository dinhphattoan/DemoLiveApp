import pg from 'pg';
import type { Client, ClientConfig } from 'pg';
import { adminConnectionString, databaseName } from './env.ts';

type Settings = Map<string, { key: string; value: string }>;

function parse(connectionString: string): Settings {
  const settings: Settings = new Map();
  for (const part of connectionString.split(';')) {
    const index = part.indexOf('=');
    if (index < 1) continue;
    const key = part.slice(0, index).trim();
    settings.set(key.toLowerCase().replaceAll(' ', ''), { key, value: part.slice(index + 1).trim() });
  }
  return settings;
}

function read(settings: Settings, ...names: string[]): string | undefined {
  for (const name of names) {
    const entry = settings.get(name);
    if (entry) return entry.value;
  }
  return undefined;
}

function clientConfig(): ClientConfig {
  const settings = parse(adminConnectionString());
  return {
    host: read(settings, 'host', 'server') ?? 'localhost',
    port: Number(read(settings, 'port') ?? 5432),
    user: read(settings, 'username', 'userid', 'user', 'uid'),
    password: read(settings, 'password', 'pwd'),
    database: read(settings, 'database', 'db') ?? 'postgres',
  };
}

/** The isolated application connection string: the admin settings pointed at the run's own database. */
export function applicationConnectionString(): string {
  const settings = parse(adminConnectionString());
  for (const alias of ['database', 'db', 'initialcatalog']) settings.delete(alias);
  settings.set('database', { key: 'Database', value: databaseName() });
  return [...settings.values()].map(({ key, value }) => `${key}=${value}`).join(';');
}

async function withAdmin(action: (client: Client) => Promise<void>): Promise<void> {
  const client = new pg.Client(clientConfig());
  await client.connect();
  try {
    await action(client);
  } finally {
    await client.end();
  }
}

export async function createDatabase(): Promise<void> {
  const name = databaseName();
  await withAdmin((client) => client.query(`CREATE DATABASE "${name}"`).then(() => undefined));
}

export async function dropDatabase(): Promise<void> {
  const name = databaseName();
  await withAdmin((client) => client.query(`DROP DATABASE IF EXISTS "${name}" WITH (FORCE)`).then(() => undefined));
}
