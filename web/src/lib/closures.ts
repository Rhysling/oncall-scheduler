// Facility closures are stored one row per day. The Facilities page enters and shows them as date ranges.

import { addDays } from './dates.ts';

/** The longest range one entry may cover, to catch a mistyped year. */
export const MAX_CLOSURE_DAYS = 366;

type ClosureDay = { facilityId: number; date: string; reason?: string | null };

/** A run of consecutive closed days at one facility with the same reason. */
export type ClosureRun = {
	facilityId: number;
	from: string;
	through: string;
	reason: string | null;
	dates: string[];
};

/** Every date from `from` through `through` (both included); `through` empty means just `from`. */
export function closureDates(from: string, through: string): string[] {
	const last = through || from;
	if (last < from) throw new Error('The Through date is before the start date.');
	const dates: string[] = [];
	for (let d = from; d <= last; d = addDays(d, 1)) {
		if (dates.length === MAX_CLOSURE_DAYS)
			throw new Error(`A closure can cover at most ${MAX_CLOSURE_DAYS} days.`);
		dates.push(d);
	}
	return dates;
}

/** Groups closed days into runs, ordered by start date and then facility. */
export function closureRuns(closures: ClosureDay[]): ClosureRun[] {
	const sorted = [...closures].sort(
		(a, b) => a.facilityId - b.facilityId || a.date.localeCompare(b.date)
	);
	const runs: ClosureRun[] = [];
	for (const c of sorted) {
		const reason = c.reason ?? null;
		const last = runs.at(-1);
		if (
			last &&
			last.facilityId === c.facilityId &&
			last.reason === reason &&
			addDays(last.through, 1) === c.date
		) {
			last.through = c.date;
			last.dates.push(c.date);
		} else {
			runs.push({
				facilityId: c.facilityId,
				from: c.date,
				through: c.date,
				reason,
				dates: [c.date]
			});
		}
	}
	return runs.sort((a, b) => a.from.localeCompare(b.from) || a.facilityId - b.facilityId);
}
