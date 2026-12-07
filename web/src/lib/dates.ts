// Dates travel as ISO strings (yyyy-MM-dd), like the API's DateOnly. All arithmetic is in UTC, so the
// browser's time zone never shifts a day.

const MONTHS = [
	'January',
	'February',
	'March',
	'April',
	'May',
	'June',
	'July',
	'August',
	'September',
	'October',
	'November',
	'December'
];
const WEEKDAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];

export type YearMonth = { year: number; month: number };

const pad = (n: number) => String(n).padStart(2, '0');

export function toIso(year: number, month: number, day: number): string {
	return `${year}-${pad(month)}-${pad(day)}`;
}

function parts(iso: string): [number, number, number] {
	const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso);
	if (!m) throw new Error(`Not an ISO date: ${iso}`);
	return [Number(m[1]), Number(m[2]), Number(m[3])];
}

/** 0 = Sunday … 6 = Saturday. */
export function weekday(iso: string): number {
	const [y, m, d] = parts(iso);
	return new Date(Date.UTC(y, m - 1, d)).getUTCDay();
}

/** The scheduler's weekend: Friday, Saturday and Sunday. */
export function isWeekend(iso: string): boolean {
	const w = weekday(iso);
	return w === 5 || w === 6 || w === 0;
}

export function daysInMonth(year: number, month: number): number {
	return new Date(Date.UTC(year, month, 0)).getUTCDate();
}

/** Every date of the month, in order. */
export function monthDays(year: number, month: number): string[] {
	return Array.from({ length: daysInMonth(year, month) }, (_, i) => toIso(year, month, i + 1));
}

export function addDays(iso: string, n: number): string {
	const [y, m, d] = parts(iso);
	const t = new Date(Date.UTC(y, m - 1, d + n));
	return toIso(t.getUTCFullYear(), t.getUTCMonth() + 1, t.getUTCDate());
}

export function monthRange(year: number, month: number): { from: string; to: string } {
	return { from: toIso(year, month, 1), to: toIso(year, month, daysInMonth(year, month)) };
}

export function addMonths({ year, month }: YearMonth, n: number): YearMonth {
	const index = year * 12 + (month - 1) + n;
	return { year: Math.floor(index / 12), month: (index % 12) + 1 };
}

export function monthName({ year, month }: YearMonth): string {
	return `${MONTHS[month - 1]} ${year}`;
}

/** "2027-02" ↔ { year: 2027, month: 2 }, as used in URLs. */
export function formatYearMonth({ year, month }: YearMonth): string {
	return `${year}-${pad(month)}`;
}

export function parseYearMonth(text: string | null): YearMonth | null {
	const m = /^(\d{4})-(\d{2})$/.exec(text ?? '');
	if (!m) return null;
	const month = Number(m[2]);
	return month >= 1 && month <= 12 ? { year: Number(m[1]), month } : null;
}

/** "Fri 5". */
export function dayLabel(iso: string): string {
	return `${WEEKDAYS[weekday(iso)]} ${parts(iso)[2]}`;
}

/** "Fri". */
export function dayOfWeekLabel(iso: string): string {
	return `${WEEKDAYS[weekday(iso)]}`;
}

/** "Feb 5, 2027". */
export function shortDate(iso: string): string {
	const [y, m, d] = parts(iso);
	return `${MONTHS[m - 1].slice(0, 3)} ${d}, ${y}`;
}

/** The month after `today`: the one usually being scheduled. */
export function nextMonth(today: Date = new Date()): YearMonth {
	return addMonths({ year: today.getFullYear(), month: today.getMonth() + 1 }, 1);
}
