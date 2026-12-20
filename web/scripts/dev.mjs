// `npm run dev`: start the Vite dev server, and the .NET API too if it isn't already running.
//
// The API is "running" when anything answers HTTP at ONCALL_API_URL (default http://localhost:5293,
// the same default vite.config.ts proxies /api to). If nothing answers and the URL is on this machine,
// this starts `dotnet run --project src/OnCall.Api --launch-profile http` and stops it again when Vite
// exits. An API that was already running is left alone. Extra arguments go to Vite
// (e.g. `npm run dev -- --port 5174`). `npm run dev:web` starts Vite alone.

import { spawn, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const defaultApiUrl = 'http://localhost:5293';
const apiUrl = process.env.ONCALL_API_URL ?? defaultApiUrl;
const webDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const repoDir = path.resolve(webDir, '..');
const isWindows = process.platform === 'win32';

/** True if anything answers HTTP at the API (a 401 from /api/auth/me counts). */
async function apiIsUp() {
	try {
		await fetch(new URL('/api/auth/me', apiUrl), { signal: AbortSignal.timeout(1500) });
		return true;
	} catch {
		return false;
	}
}

/** Copy a child's output to ours with a prefix on each line, so API and Vite logs can be told apart. */
function prefixLines(stream, out, prefix) {
	let partial = '';
	stream.setEncoding('utf8');
	stream.on('data', (chunk) => {
		const lines = (partial + chunk).split(/\r?\n/);
		partial = lines.pop();
		for (const line of lines) out.write(`${prefix}${line}\n`);
	});
	stream.on('end', () => partial && out.write(`${prefix}${partial}\n`));
}

/** Stop a child and everything it started (`dotnet run` starts the API as its own process). */
function stopTree(child) {
	if (!child || child.exitCode !== null) return;
	if (isWindows)
		spawnSync('taskkill', ['/pid', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
	else child.kill('SIGTERM');
}

let api = null;
let shuttingDown = false;

if (await apiIsUp()) {
	console.log(`[dev] API already running at ${apiUrl}`);
} else if (!['localhost', '127.0.0.1', '[::1]'].includes(new URL(apiUrl).hostname)) {
	console.warn(
		`[dev] Nothing answers at ${apiUrl}, and it isn't on this machine, so it isn't started here.`
	);
} else {
	console.log(`[dev] API not running at ${apiUrl}; starting it with dotnet run`);
	// UseAppHost=false runs the API as `dotnet OnCall.Api.dll` rather than a freshly built, unsigned
	// OnCall.Api.exe, which Windows Smart App Control blocks.
	const args = ['run', '--project', 'src/OnCall.Api', '--launch-profile', 'http', '-p:UseAppHost=false'];
	if (apiUrl !== defaultApiUrl) args.push('--urls', apiUrl);
	api = spawn('dotnet', args, { cwd: repoDir, stdio: ['ignore', 'pipe', 'pipe'] });
	prefixLines(api.stdout, process.stdout, '[api] ');
	prefixLines(api.stderr, process.stderr, '[api] ');
	api.on('error', (err) => console.error(`[dev] Could not start the API: ${err.message}`));
	api.on('exit', (code) => {
		if (!shuttingDown)
			console.error(`[dev] The API stopped (exit code ${code}). Vite keeps running.`);
	});
	// Say when it is ready: the first build can take a while, and /api calls fail until then.
	(async () => {
		while (api.exitCode === null && !shuttingDown) {
			if (await apiIsUp()) return console.log(`[dev] API is up at ${apiUrl}`);
			await new Promise((r) => setTimeout(r, 1000));
		}
	})();
}

const viteBin = path.join(webDir, 'node_modules', 'vite', 'bin', 'vite.js');
const vite = spawn(process.execPath, [viteBin, 'dev', '--host', ...process.argv.slice(2)], {
	cwd: webDir,
	stdio: 'inherit'
});

function shutDown(code) {
	if (shuttingDown) return;
	shuttingDown = true;
	stopTree(api);
	stopTree(vite);
	process.exit(code ?? 0);
}

vite.on('exit', (code) => shutDown(code));
for (const signal of ['SIGINT', 'SIGTERM', 'SIGHUP']) process.on(signal, () => shutDown(0));
