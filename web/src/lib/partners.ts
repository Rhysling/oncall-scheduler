import { isWeekend } from '#lib/dates.ts';

/** The facility links that let one provider cover two facilities on a day. */
export type FacilityLinks = {
	coveredWithId?: number | null;
	weekendWithId?: number | null;
	weekendFallbackId?: number | null;
};

/**
 * The facilities a facility may share its provider with on a date: the one it is covered with, every day; on a
 * weekend day (Fri–Sun), also the one it is covered with on weekends, and its weekend fallback.
 */
export function partnersOf(f: FacilityLinks | undefined, date: string): number[] {
	if (!f) return [];
	if (f.coveredWithId != null) return [f.coveredWithId];
	if (!isWeekend(date) || f.weekendWithId == null) return [];
	return f.weekendFallbackId == null ? [f.weekendWithId] : [f.weekendWithId, f.weekendFallbackId];
}

/**
 * The partner facility (see partnersOf) whose provider on the date is `providerId`, so the cell can say "via" it;
 * undefined when the provider covers this facility on its own. `providerAt` gives a facility's provider that day.
 */
export function viaPartner(
	f: FacilityLinks | undefined,
	date: string,
	providerId: number,
	providerAt: (facilityId: number) => number | undefined
): number | undefined {
	return partnersOf(f, date).find((id) => providerAt(id) === providerId);
}
