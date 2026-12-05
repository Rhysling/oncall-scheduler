// Preference scales (OnCall.Domain.DatePreference / FacilityPreference) and the day-of-week rule lookup that
// mirrors ScheduleProblem.WeeklyRuleFor, so the UI shows the same effective preference the solver uses.

import type { Schemas } from './api/client.ts';
import { weekday } from './dates.ts';

export type DateLevel = { value: number; label: string; hint: string };

/** −3 Forbidden … +3 Must. The ends are hard rules; the middle is soft. */
export const DATE_LEVELS: DateLevel[] = [
	{ value: -3, label: 'Forbidden', hint: 'Never on call (hard rule)' },
	{ value: -2, label: 'Avoid strongly', hint: 'Only if really needed' },
	{ value: -1, label: 'Avoid', hint: 'Rather not' },
	{ value: 0, label: 'Neutral', hint: 'No preference' },
	{ value: 1, label: 'Prefer', hint: 'Would like to be on call' },
	{ value: 2, label: 'Prefer strongly', hint: 'Would very much like to be on call' },
	{ value: 3, label: 'Must', hint: 'Always on call (hard rule)' }
];

export function dateLevelLabel(value: number): string {
	return DATE_LEVELS.find((l) => l.value === value)?.label ?? String(value);
}

/** 0 Cannot … 5. Missing entries mean the default, 3. Only Cannot is a hard rule. */
export const FACILITY_DEFAULT = 3;

export const FACILITY_LEVELS: DateLevel[] = [
	{ value: 0, label: '0 · Cannot', hint: 'Never assigned here (hard rule)' },
	{ value: 1, label: '1 · Least', hint: 'Least preferred' },
	{ value: 2, label: '2', hint: 'Less preferred than usual' },
	{ value: 3, label: '3 · Default', hint: 'The usual preference' },
	{ value: 4, label: '4', hint: 'More preferred than usual' },
	{ value: 5, label: '5 · Most', hint: 'Most preferred' }
];

type Rule = Schemas['RuleDto'];

const DAY_NAMES = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];

/**
 * The enabled day-of-week rule that sets a provider's preference on a date when no preference is entered
 * for that date, or null. The strongest rule wins; at equal strength, the negative one.
 */
export function weeklyRuleFor(rules: Rule[], providerId: number, date: string): Rule | null {
	const day = DAY_NAMES[weekday(date)];
	let best: Rule | null = null;
	for (const r of rules) {
		if (r.type !== 'DayOfWeek' || !r.enabled || r.providerId !== providerId) continue;
		if (r.preference == null || !r.days?.includes(day as never)) continue;
		if ((r.from && date < r.from) || (r.to && date > r.to)) continue;
		if (
			!best ||
			Math.abs(r.preference) > Math.abs(best.preference!) ||
			(Math.abs(r.preference) === Math.abs(best.preference!) && r.preference < best.preference!)
		)
			best = r;
	}
	return best;
}
