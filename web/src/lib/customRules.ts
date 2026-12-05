// Custom (ad hoc) rules: plain-language descriptions and the form model used by the Rules page.
// The rule shapes mirror OnCall.Api.Endpoints.RuleDto; meanings mirror OnCall.Domain.AdHocRules.

import type { Schemas } from './api/client.ts';
import { shortDate } from './dates.ts';
import { dateLevelLabel } from './preferences.ts';

export type Rule = Schemas['RuleDto'];
export type RuleType = Schemas['RuleType'];
export type Weekday = NonNullable<Rule['days']>[number];
export type Strength = 'Mild' | 'Strong' | 'Hard';

/** Monday first, as the scheduler's weeks are read. */
export const WEEKDAYS: { value: Weekday; short: string }[] = [
	{ value: 'Monday', short: 'Mon' },
	{ value: 'Tuesday', short: 'Tue' },
	{ value: 'Wednesday', short: 'Wed' },
	{ value: 'Thursday', short: 'Thu' },
	{ value: 'Friday', short: 'Fri' },
	{ value: 'Saturday', short: 'Sat' },
	{ value: 'Sunday', short: 'Sun' }
];

export const RULE_TYPES: { value: RuleType; label: string; help: string }[] = [
	{
		value: 'DayOfWeek',
		label: 'Weekly preference',
		help: 'A standing date preference for certain weekdays, e.g. “avoid Mondays”. A preference entered for a specific date wins over it.'
	},
	{
		value: 'KeepApart',
		label: 'Keep apart',
		help: 'Two providers should not be on call on the same day (at any facilities).'
	},
	{
		value: 'Requires',
		label: 'Works only with',
		help: 'A provider should be on call only on days another provider is also on call.'
	},
	{
		value: 'ConsecutiveDays',
		label: 'Consecutive days',
		help: 'No more than a set number of on-call days in a row. A rule for one provider replaces the rule for everyone.'
	},
	{
		value: 'MonthlyLimit',
		label: 'Monthly limits',
		help: 'A minimum and/or maximum number of on-call days in a month.'
	}
];

export const STRENGTHS: { value: Strength; label: string; help: string }[] = [
	{ value: 'Mild', label: 'Mild', help: 'Soft: costs a little each time it is broken' },
	{ value: 'Strong', label: 'Strong', help: 'Soft: costs twice as much as Mild' },
	{ value: 'Hard', label: 'Hard', help: 'Must hold; the solver fails rather than break it' }
];

/** Weekly-rule preferences: the date scale without Neutral. */
export const WEEKLY_PREFERENCES = [-3, -2, -1, 1, 2, 3];

export function typeLabel(type: RuleType): string {
	return RULE_TYPES.find((t) => t.value === type)?.label ?? type;
}

/** "Mon, Wed", "Mon–Fri", "Fri–Sun", "every day". Runs of three or more consecutive days are collapsed. */
export function daysText(days: Weekday[] | null | undefined): string {
	if (!days || days.length === 0 || days.length === 7) return 'every day';
	const idx = WEEKDAYS.map((w, i) => (days.includes(w.value) ? i : -1)).filter((i) => i >= 0);
	const parts: string[] = [];
	for (let i = 0; i < idx.length;) {
		let j = i;
		while (j + 1 < idx.length && idx[j + 1] === idx[j] + 1) j++;
		const [a, b] = [WEEKDAYS[idx[i]].short, WEEKDAYS[idx[j]].short];
		if (j - i >= 2) parts.push(`${a}–${b}`);
		else parts.push(...idx.slice(i, j + 1).map((k) => WEEKDAYS[k].short));
		i = j + 1;
	}
	return parts.join(', ');
}

/** "", "from Feb 1, 2027", "until …", "Feb 1, 2027 – Mar 31, 2027". */
export function periodText(rule: Pick<Rule, 'from' | 'to'>): string {
	if (rule.from && rule.to) return `${shortDate(rule.from)} – ${shortDate(rule.to)}`;
	if (rule.from) return `from ${shortDate(rule.from)}`;
	if (rule.to) return `until ${shortDate(rule.to)}`;
	return '';
}

/** The rule as a sentence, e.g. "Dr Chen: Avoid on Mon". */
export function describe(rule: Rule, nameOf: (id: number | null | undefined) => string): string {
	const who = nameOf(rule.providerId);
	const other = nameOf(rule.otherProviderId);
	const onDays = rule.days && rule.days.length > 0 && rule.days.length < 7;
	switch (rule.type) {
		case 'DayOfWeek':
			return `${who}: ${dateLevelLabel(rule.preference ?? 0)} on ${daysText(rule.days)}`;
		case 'KeepApart':
			return `${who} and ${other} not on call the same day${onDays ? ` (${daysText(rule.days)})` : ''}`;
		case 'Requires':
			return `${who} on call only when ${other} is also on call${onDays ? ` (${daysText(rule.days)})` : ''}`;
		case 'ConsecutiveDays':
			return `${rule.providerId == null ? 'Everyone' : who}: at most ${rule.maxDays} day${rule.maxDays === 1 ? '' : 's'} in a row`;
		case 'MonthlyLimit': {
			const min = rule.minDays,
				max = rule.maxDays;
			const range =
				min != null && max != null
					? min === max
						? `exactly ${min}`
						: `${min} to ${max}`
					: min != null
						? `at least ${min}`
						: `at most ${max}`;
			return `${who}: ${range} days a month`;
		}
		default:
			return String(rule.type);
	}
}

/**
 * What a bound `<input type="number">` holds: Svelte gives a number once something is typed, and
 * '' or null (or undefined) when the box is empty or not a number.
 */
export type NumberInput = number | string | null | undefined;

/** A day count from a number input, or null when it is empty or not a whole number. */
export function count(v: NumberInput): number | null {
	if (v == null || String(v).trim() === '') return null;
	const x = Number(v);
	return Number.isInteger(x) ? x : null;
}

/** The editing form: every field of every type, as the inputs hold them. */
export type RuleForm = {
	id: number; // 0 = new
	type: RuleType;
	providerId: string; // '' = none / everyone
	otherProviderId: string;
	days: Weekday[];
	preference: string;
	strength: Strength;
	minDays: NumberInput; // number inputs hold a number once typed in, '' or null when empty
	maxDays: NumberInput;
	from: string;
	to: string;
	enabled: boolean;
	note: string;
};

export function blankForm(type: RuleType = 'DayOfWeek'): RuleForm {
	return {
		id: 0,
		type,
		providerId: '',
		otherProviderId: '',
		days: [],
		preference: '-1',
		strength: 'Strong',
		minDays: '',
		maxDays: '',
		from: '',
		to: '',
		enabled: true,
		note: ''
	};
}

export function toForm(rule: Rule): RuleForm {
	const s = (v: number | null | undefined) => (v == null ? '' : String(v));
	return {
		id: rule.id,
		type: rule.type,
		providerId: s(rule.providerId),
		otherProviderId: s(rule.otherProviderId),
		days: [...(rule.days ?? [])],
		preference: s(rule.preference) || '-1',
		strength: (rule.strength as Strength | null) ?? 'Strong',
		minDays: s(rule.minDays),
		maxDays: s(rule.maxDays),
		from: rule.from ?? '',
		to: rule.to ?? '',
		enabled: rule.enabled,
		note: rule.note ?? ''
	};
}

/** The DTO to send: only the fields the type uses, the rest null. */
export function fromForm(f: RuleForm): Rule {
	const n = (v: string) => (v === '' ? null : Number(v));
	const t = f.type;
	const days = WEEKDAYS.map((w) => w.value).filter((d) => f.days.includes(d));
	return {
		id: f.id,
		type: t,
		providerId: n(f.providerId),
		otherProviderId: t === 'KeepApart' || t === 'Requires' ? n(f.otherProviderId) : null,
		days: t === 'DayOfWeek' || t === 'KeepApart' || t === 'Requires' ? days : null,
		preference: t === 'DayOfWeek' ? Number(f.preference) : null,
		strength: t === 'DayOfWeek' ? null : f.strength,
		minDays: t === 'MonthlyLimit' ? count(f.minDays) : null,
		maxDays: t === 'ConsecutiveDays' || t === 'MonthlyLimit' ? count(f.maxDays) : null,
		from: f.from || null,
		to: f.to || null,
		enabled: f.enabled,
		note: f.note.trim() || null
	};
}

/** What the form still needs before it can be saved, or null when it is complete. */
export function formProblem(f: RuleForm): string | null {
	const t = f.type;
	if (t !== 'ConsecutiveDays' && !f.providerId) return 'Choose a provider.';
	if ((t === 'KeepApart' || t === 'Requires') && !f.otherProviderId)
		return 'Choose the second provider.';
	if ((t === 'KeepApart' || t === 'Requires') && f.providerId === f.otherProviderId)
		return 'Choose two different providers.';
	if (t === 'DayOfWeek' && f.days.length === 0) return 'Choose at least one weekday.';
	if (t === 'ConsecutiveDays' && !((count(f.maxDays) ?? 0) >= 1))
		return 'Enter a maximum of at least 1 day.';
	if (t === 'MonthlyLimit') {
		if (count(f.minDays) == null && count(f.maxDays) == null)
			return 'Enter a minimum, a maximum, or both.';
		if ((count(f.minDays) ?? 0) > (count(f.maxDays) ?? Infinity))
			return 'The minimum is above the maximum.';
	}
	if (f.from && f.to && f.to < f.from) return 'The rule ends before it starts.';
	return null;
}
