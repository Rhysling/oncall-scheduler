// The printable calendar of a schedule: one landscape letter page per month, each day listing Facility-Provider.

import type { AuditEntry, Closure, Facility, Provider, Slot } from '#lib/api/client.ts';
import { daysInMonth, toIso, weekday } from '#lib/dates.ts';

/** The month as weeks from Sunday to Saturday; days outside the month are null. */
export function calendarWeeks(year: number, month: number): (string | null)[][] {
	const cells: (string | null)[] = Array(weekday(toIso(year, month, 1))).fill(null);
	for (let d = 1; d <= daysInMonth(year, month); d++) cells.push(toIso(year, month, d));
	while (cells.length % 7 !== 0) cells.push(null);
	return Array.from({ length: cells.length / 7 }, (_, i) => cells.slice(i * 7, i * 7 + 7));
}

/** One line in a day: "AH-Fouke", or "AH-—" (provider null) where a facility needing coverage has nobody. */
export type DayLine = { facility: string; provider: string | null };

/**
 * The lines for each date of the month, facilities by code. A facility is listed on a day when it has a provider,
 * or when it needs coverage (open that day and not closed) but has none.
 */
export function dayLines(
	dates: string[],
	slots: Slot[],
	facilities: Facility[],
	providers: Provider[],
	closures: Closure[]
): Map<string, DayLine[]> {
	const shortName = new Map(providers.map((p) => [p.id, p.shortName]));
	const byKey = new Map(slots.map((s) => [`${s.facilityId}|${s.date}`, s]));
	const closed = new Set(closures.map((c) => `${c.facilityId}|${c.date}`));
	const ordered = [...facilities].sort((a, b) => a.code.localeCompare(b.code));
	const result = new Map<string, DayLine[]>();
	for (const date of dates) {
		const lines: DayLine[] = [];
		for (const f of ordered) {
			const slot = byKey.get(`${f.id}|${date}`);
			if (slot) {
				lines.push({
					facility: f.code,
					provider: shortName.get(slot.providerId) ?? `#${slot.providerId}`
				});
				continue;
			}
			const open = (!f.activeFrom || date >= f.activeFrom) && (!f.activeTo || date <= f.activeTo);
			if (open && !closed.has(`${f.id}|${date}`)) lines.push({ facility: f.code, provider: null });
		}
		result.set(date, lines);
	}
	return result;
}

/** How many times a schedule of record was changed after it was published (or imported), and the last change. */
export type Revision = { number: number; lastChangedAt: string; lastChangedBy: string };

/**
 * Revisions from the audit trail: edits to a provider or backup. Entries written by one action (a change that a
 * covered-with facility follows writes two) count once: consecutive entries by the same person making the same
 * change (field, date, old and new provider) at another facility. Null when there are no edits.
 */
export function revision(audit: AuditEntry[]): Revision | null {
	const edits = audit
		.filter((a) => a.field === 'provider' || a.field === 'backup')
		.sort((a, b) => a.id - b.id);
	if (edits.length === 0) return null;
	let number = 0;
	let previous: AuditEntry | null = null;
	for (const e of edits) {
		const sameAction =
			previous !== null &&
			previous.changedBy === e.changedBy &&
			previous.field === e.field &&
			previous.date === e.date &&
			previous.oldProviderId === e.oldProviderId &&
			previous.newProviderId === e.newProviderId &&
			previous.facilityId !== e.facilityId;
		if (!sameAction) number++;
		previous = e;
	}
	const last = edits[edits.length - 1];
	return { number, lastChangedAt: last.changedAt, lastChangedBy: last.changedBy };
}
