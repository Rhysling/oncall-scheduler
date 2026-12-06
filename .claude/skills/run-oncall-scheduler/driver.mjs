// Drives the OnCall Scheduler web UI in headless Microsoft Edge (Playwright, channel 'msedge').
// Reads one command per line from stdin; see SKILL.md for the command list.
//
//   node .claude/skills/run-oncall-scheduler/driver.mjs <screenshot-dir> < script.txt
//
// Env: ONCALL_URL (default http://localhost:5173, the Vite dev server), ONCALL_USER / ONCALL_PASSWORD
// (default admin / admin, the Development login when Auth:PasswordHash is unset).

import { mkdirSync } from 'node:fs';
import { createInterface } from 'node:readline';
import { chromium } from 'playwright';

const BASE = process.env.ONCALL_URL ?? 'http://localhost:5173';
const OUT = process.argv[2] ?? 'shots';
mkdirSync(OUT, { recursive: true });

const errors = [];
const browser = await chromium.launch({ channel: 'msedge' });
const page = await (await browser.newContext({ viewport: { width: 1500, height: 1000 } })).newPage();
page.setDefaultTimeout(10_000); // a wrong target fails in 10 s, not 30; `wait` allows 60 s (solving)
page.on('console', (m) => m.type() === 'error' && errors.push(m.text()));
page.on('pageerror', (e) => errors.push(String(e)));
// confirm()/alert() dialogs (Delete, Publish) are accepted and echoed, so a script can delete things.
page.on('dialog', async (d) => {
	console.log(`  [dialog accepted] ${d.message().replace(/\s+/g, ' ')}`);
	await d.accept();
});

// Edits save through fetch calls the page starts on its own; count them so commands can wait for the save.
let inflight = 0;
page.on('request', () => inflight++);
page.on('requestfinished', () => inflight--);
page.on('requestfailed', () => inflight--);
async function settle() {
	await page.waitForTimeout(100);
	for (let i = 0; inflight > 0 && i < 100; i++) await page.waitForTimeout(100);
}

/**
 * A locator from "label=…", "role=button:Name", "text=…", or a CSS selector.
 * label= tries, in order: an exact accessible name; a control inside a <label> whose text STARTS with the
 * words (a <select> wrapped in its label has every option's text in its name, so exact fails, and
 * "contains" would also hit e.g. a Type select with a "Weekly preference" option); then "contains".
 */
async function find(target) {
	if (target.startsWith('label=')) {
		const text = target.slice(6);
		const exact = page.getByLabel(text, { exact: true });
		if ((await exact.count()) > 0) return exact.first();
		const escaped = text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
		const wrapped = page
			.locator('label')
			.filter({ hasText: new RegExp(`^\\s*${escaped}`) })
			.locator('select, input, textarea');
		if ((await wrapped.count()) > 0) return wrapped.first();
		return page.getByLabel(text).first();
	}
	if (target.startsWith('text=')) return page.getByText(target.slice(5));
	if (target.startsWith('role=')) {
		const [role, name] = target.slice(5).split(/:(.*)/s);
		return page.getByRole(role, name ? { name, exact: true } : {}).first();
	}
	return page.locator(target).first();
}

async function api(method, path, data) {
	const res = await page.request.fetch(`${BASE}${path}`, { method, data });
	if (!res.ok()) throw new Error(`${method} ${path} → ${res.status()} ${await res.text()}`);
	return res.status() === 204 ? null : res.json().catch(() => null);
}

async function login() {
	await page.goto(`${BASE}/login`);
	await page.locator('input[autocomplete=username]').fill(process.env.ONCALL_USER ?? 'admin');
	await page.locator('input[type=password]').fill(process.env.ONCALL_PASSWORD ?? 'admin');
	await page.getByRole('button', { name: 'Sign in' }).click();
	await page.waitForURL((u) => !u.pathname.startsWith('/login'));
}

/** Sample data at the real scale (11 providers, 4 open facilities + 1 closed). Skipped if providers exist. */
async function seed() {
	if ((await api('GET', '/api/providers')).length > 0) return 'already has providers; not seeded';
	const names = ['Adams', 'Baker', 'Chen', 'Diaz', 'Evans', 'Foster', 'Garcia', 'Hughes', 'Ito', 'Jones', 'Khan'];
	for (const n of names)
		await api('POST', '/api/providers', { name: `Dr ${n}`, shortName: `Dr${n}`, notes: null });
	for (const [name, code, activeTo] of [
		['North', 'NOR', null],
		['South', 'SOU', null],
		['East', 'EST', null],
		['West', 'WST', null],
		['Old Mill', 'MIL', '2026-06-30']
	])
		await api('POST', '/api/facilities', { name, code, activeFrom: null, activeTo, notes: null });
	const providers = await api('GET', '/api/providers');
	const id = (n) => providers.find((p) => p.name === `Dr ${n}`).id;
	await api('PUT', `/api/providers/${id('Ito')}/fte-periods`, [{ from: '2027-01-15', to: null, ftePercent: 100 }]);
	await api('POST', '/api/rules', {
		id: 0, type: 'DayOfWeek', providerId: id('Chen'), otherProviderId: null, days: ['Monday'], preference: -1,
		strength: null, minDays: null, maxDays: null, from: null, to: null, enabled: true, note: null
	});
	await api('PUT', '/api/holidays/2027-01-18', { name: 'MLK Day' });
	await api('PUT', `/api/preferences/dates/${id('Adams')}/2027-01-05`, { value: 2 });
	return 'seeded: 11 providers, 5 facilities (Old Mill closed), Ito from 2027-01-15, Chen avoids Mondays, MLK Day';
}

// Commands get the rest of the line. Two-part commands (fill, select) split it into target and value:
// quote a target that contains spaces, e.g.  select "label=Dr Baker, Jan 7, 2027" 3
function split(rest) {
	const m = /^(?:"([^"]*)"|(\S+))\s*(.*)$/.exec(rest);
	if (!m) throw new Error('needs a target and a value');
	return [m[1] ?? m[2], m[3]];
}

const commands = {
	login: async () => (await login(), `at ${page.url()}`),
	seed,
	nav: async (path) => (await page.goto(`${BASE}${path}`), await page.waitForLoadState('networkidle'), page.url()),
	wait: async (target) => (await (await find(target)).waitFor({ timeout: 60_000 }), 'ok'),
	shot: async (rest) => {
		const [name, full] = rest.split(/\s+/);
		const path = `${OUT}/${name}.png`;
		await page.screenshot({ path, fullPage: full === 'full' });
		return path;
	},
	click: async (target) => (await (await find(target)).click(), await settle(), 'ok'),
	fill: async (rest) => {
		const [target, value] = split(rest);
		return (await (await find(target)).fill(value), 'ok');
	},
	// A file for an <input type=file>: upload "label=CSV file" C:/path/history.csv
	upload: async (rest) => {
		const [target, path] = split(rest);
		return (await (await find(target)).setInputFiles(path), await settle(), 'ok');
	},
	select: async (rest) => {
		const [target, value] = split(rest);
		return (await (await find(target)).selectOption(value), await settle(), 'ok');
	},
	check: async (target) => (await (await find(target)).check(), await settle(), 'ok'),
	value: async (target) => (await find(target)).evaluate((el) => (el.tagName === 'SELECT' ? el.options[el.selectedIndex].text : el.value)),
	text: async (target) => (await (await find(target)).innerText()).replace(/\s+/g, ' ').trim(),
	texts: async (selector) => (await page.locator(selector).allInnerTexts()).map((t) => t.replace(/\s+/g, ' ').trim()).join(' | '),
	get: async (path) => JSON.stringify(await api('GET', path)),
	errors: async () => (errors.length ? errors.join('\n  ') : 'none'),
	sleep: async (ms) => (await page.waitForTimeout(Number(ms)), 'ok'),
	// Resize the browser window: viewport 1000 700
	viewport: async (rest) => {
		const [width, height] = rest.split(/\s+/).map(Number);
		return (await page.setViewportSize({ width, height }), await page.waitForTimeout(100), 'ok');
	},
	// Scroll a scroll box to x, y pixels (the page itself: window): scroll .grid-wrap 400 600
	scroll: async (rest) => {
		const [target, xy] = split(rest);
		const [x, y] = xy.split(/\s+/).map(Number);
		if (target === 'window') await page.evaluate(([x, y]) => window.scrollTo(x, y), [x, y]);
		else await (await find(target)).evaluate((el, [x, y]) => el.scrollTo(x, y), [x, y]);
		return (await page.waitForTimeout(100), 'ok');
	},
	// Size of an element's box and of its scrollable content: box .grid-wrap
	box: async (target) =>
		(await find(target)).evaluate((el) => {
			const r = el.getBoundingClientRect();
			return `top ${Math.round(r.top)} bottom ${Math.round(r.bottom)} width ${Math.round(r.width)} (content ${el.scrollWidth}x${el.scrollHeight}, window ${innerWidth}x${innerHeight})`;
		})
};

function parse(line) {
	const [, cmd, rest] = /^(\S+)\s*(.*)$/.exec(line);
	return [cmd, rest.replace(/^"(.*)"$/, '$1')];
}

let failed = false;
let reported = 0; // page errors already printed
for await (const raw of createInterface({ input: process.stdin })) {
	const line = raw.trim();
	if (!line || line.startsWith('#')) continue;
	const [cmd, rest] = parse(line);
	const fn = commands[cmd];
	try {
		if (!fn) throw new Error(`unknown command "${cmd}" (known: ${Object.keys(commands).join(', ')})`);
		console.log(`> ${line}\n  ${await fn(rest)}`);
	} catch (e) {
		failed = true;
		console.log(`> ${line}\n  FAILED: ${e.message.split('\n')[0]}`);
	}
	// An uncaught exception in the page (SvelteKit then shows "500 Internal Error") is reported right
	// after the command that caused it; otherwise every later command just times out.
	const crashes = errors.slice(reported).filter((m) => !m.startsWith('Failed to load resource'));
	reported = errors.length;
	for (const m of crashes) console.log(`  PAGE ERROR: ${m.split('\n')[0]}`);
}
await browser.close();
process.exit(failed ? 1 : 0);
