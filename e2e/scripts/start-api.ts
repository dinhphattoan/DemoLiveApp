import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import path from 'node:path';
import { createDatabase, dropDatabase, applicationConnectionString } from '../support/database.ts';
import { apiPort, apiUrl, databaseName, demoPassword, demoUsers, e2eRoot, repoRoot, webUrl } from '../support/env.ts';

// Playwright webServer entry point: builds the API into e2e/.api-build, creates this
// run's database, then runs the API in the Testing environment. If the API cannot
// start, this process removes the database it created before exiting.
const buildRoot = path.join(e2eRoot, '.api-build');
const projectPath = path.join(repoRoot, 'src', 'LibraryBooking.Api', 'LibraryBooking.Api.csproj');
const outputDirectory = path.join(buildRoot, 'bin', 'LibraryBooking.Api', 'release');
const startTimeoutMs = Number(process.env.E2E_API_START_TIMEOUT_MS ?? 150_000);

let api: ChildProcess | undefined;
let databaseCreated = false;
let stopping = false;

async function cleanup(exitCode: number): Promise<never> {
  if (!stopping) {
    stopping = true;
    if (api && api.exitCode === null) api.kill();
    if (databaseCreated) {
      try {
        await dropDatabase();
        console.log(`[e2e-api] dropped ${databaseName()}`);
      } catch (error) {
        console.error(`[e2e-api] could not drop ${databaseName()}:`, error instanceof Error ? error.message : error);
      }
    }
  }
  process.exit(exitCode);
}

function build(): void {
  if (process.env.E2E_SKIP_API_BUILD === '1') return;
  const result = spawnSync('dotnet', ['build', projectPath, '-c', 'Release', '--artifacts-path', buildRoot, '-nologo', '-v', 'q'], {
    cwd: repoRoot,
    stdio: 'inherit',
  });
  if (result.status !== 0) {
    console.error('[e2e-api] dotnet build failed.');
    process.exit(1);
  }
}

function apiEnvironment(): NodeJS.ProcessEnv {
  const env: NodeJS.ProcessEnv = { ...process.env };
  delete env.ConnectionStrings__TestAdmin;
  for (const user of demoUsers) delete env[`E2E_DEMO_PASSWORD_${user.toUpperCase()}`];
  Object.assign(env, {
    ASPNETCORE_ENVIRONMENT: 'Testing',
    ASPNETCORE_URLS: `http://localhost:${apiPort}`,
    DOTNET_NOLOGO: '1',
    ConnectionStrings__Default: applicationConnectionString(),
    Database__MigrateOnStartup: 'true',
    Seed__Reference: 'true',
    Seed__Demo: 'true',
    Demo__ShowCredentials: 'true',
    Auth__CookieSameSite: 'Lax',
    Auth__CookieSecure: 'None',
    Cors__AllowedOrigins__0: webUrl,
    Logging__LogLevel__Default: 'Warning',
    'Logging__LogLevel__Microsoft.AspNetCore.Antiforgery': 'Error',
  });
  for (const user of demoUsers) env[`Demo__Passwords__${user}`] = demoPassword(user);
  return env;
}

async function waitUntilReady(): Promise<void> {
  const deadline = Date.now() + startTimeoutMs;
  while (Date.now() < deadline) {
    if (api?.exitCode !== null) throw new Error(`the API exited with code ${api?.exitCode}`);
    try {
      const response = await fetch(`${apiUrl}/api/auth/demo-accounts`);
      if (response.ok && ((await response.json()) as unknown[]).length === demoUsers.length) return;
    } catch {
      // Not listening yet.
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`the API was not ready within ${startTimeoutMs} ms`);
}

for (const signal of ['SIGINT', 'SIGTERM', 'SIGHUP'] as const) {
  process.on(signal, () => void cleanup(0));
}

build();
await createDatabase();
databaseCreated = true;
console.log(`[e2e-api] created ${databaseName()}`);

api = spawn('dotnet', [path.join(outputDirectory, 'LibraryBooking.Api.dll')], {
  cwd: outputDirectory,
  env: apiEnvironment(),
  stdio: 'inherit',
});
api.on('exit', (code) => {
  if (!stopping) {
    console.error(`[e2e-api] API exited with code ${code}`);
    void cleanup(code ?? 1);
  }
});

try {
  await waitUntilReady();
  console.log(`[e2e-api] ready at ${apiUrl}`);
} catch (error) {
  console.error(`[e2e-api] startup failed: ${error instanceof Error ? error.message : String(error)}`);
  await cleanup(1);
}
