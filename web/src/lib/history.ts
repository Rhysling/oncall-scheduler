// Checks for imported history: how much of each month is covered, and history the balancing would misread.
import { addMonths, monthDays, type YearMonth } from './dates.ts';

export type CoverageRow = { facilityId: number; date: string; providerId: number };
export type FacilityRange = {
	id: number;
	activeFrom?: string | null;
	activeTo?: string | null;
};
export type ClosureDay = { facilityId: number; date: string };
export type FteRange = { from: string; to?: string | null; ftePercent: number };

export type MonthCoverage = YearMonth & {
	/** Facility-days that needed coverage: facility open, not closed that day. */
	needed: number;
	/** Facility-days with coverage of record (actual or imported, else published). */
	covered: number;
	/** Needed facility-days with no coverage of record. */
	missing: number;
};

/** Every month from `from` through `to`, inclusive. */
export function monthsBetween(from: YearMonth, to: YearMonth): YearMonth[] {
	const months: YearMonth[] = [];
	for (let m = from; m.year * 12 + m.month <= to.year * 12 + to.month; m = addMonths(m, 1))
		months.push(m);
	return months;
}

const isOpen = (f: FacilityRange, date: string) =>
	(!f.activeFrom || date >= f.activeFrom) && (!f.activeTo || date <= f.activeTo);

/** Needed, covered and missing facility-days for each month. */
export function coverageByMonth(
	months: YearMonth[],
	facilities: FacilityRange[],
	closures: ClosureDay[],
	coverage: CoverageRow[]
): MonthCoverage[] {
	const closed = new Set(closures.map((c) => `${c.facilityId}|${c.date}`));
	const covered = new Set(coverage.map((c) => `${c.facilityId}|${c.date}`));
	return months.map(({ year, month }) => {
		let needed = 0;
		let have = 0;
		for (const date of monthDays(year, month))
			for (const f of facilities) {
				if (!isOpen(f, date) || closed.has(`${f.id}|${date}`)) continue;
				needed++;
				if (covered.has(`${f.id}|${date}`)) have++;
			}
		const inMonth = coverage.filter((c) =>
			c.date.startsWith(`${year}-${String(month).padStart(2, '0')}-`)
		).length;
		return { year, month, needed, covered: inMonth, missing: needed - have };
	});
}

export type FteGap = { providerId: number; days: number; first: string; last: string };

/**
 * History days a provider worked outside their FTE periods (or in a period at 0%). Balancing gives them no share
 * for those days but still counts the work, so they would look over-worked. A provider with no periods counts as
 * always active.
 */
export function fteGaps(coverage: CoverageRow[], fte: Map<number, FteRange[]>): FteGap[] {
	const gaps = new Map<number, FteGap>();
	for (const c of [...coverage].sort((a, b) => a.date.localeCompare(b.date))) {
		const periods = fte.get(c.providerId) ?? [];
		if (periods.length === 0) continue;
		const active = periods.some(
			(p) => p.ftePercent > 0 && c.date >= p.from && (!p.to || c.date <= p.to)
		);
		if (active) continue;
		const gap = gaps.get(c.providerId);
		if (gap) {
			gap.days++;
			gap.last = c.date;
		} else
			gaps.set(c.providerId, { providerId: c.providerId, days: 1, first: c.date, last: c.date });
	}
	return [...gaps.values()];
}
