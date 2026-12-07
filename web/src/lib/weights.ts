// Plain-language descriptions of the scoring weights (OnCall.Domain.ScoringWeights), with an example of what a
// value means in points.
import type { Schemas } from './api/client.ts';

export type Weights = Schemas['ScoringWeights'];
export type WeightKey = keyof Weights;

export type WeightField = {
	key: WeightKey;
	label: string;
	/** What one unit of the weight is charged for. */
	unit: string;
	/** What the given value means, in points. */
	example: (w: number) => string;
};

export type WeightGroup = { title: string; note?: string; fields: WeightField[] };

const pts = (n: number) => `${n} point${n === 1 ? '' : 's'}`;

/** A balancing weight is per tenth of a day, applied to every provider's deviation plus the largest one again. */
const fairShare = (w: number) =>
	`One day over or under the fair share costs ${pts(10 * w)}, and the largest deviation counts twice.`;

export const WEIGHT_GROUPS: WeightGroup[] = [
	{
		title: 'Preferences',
		fields: [
			{
				key: 'datePreference',
				label: 'Date preferences',
				unit: 'per level',
				example: (w) =>
					`Working an Avoid date costs ${pts(w)}, Avoid strongly ${pts(2 * w)}. Missing a Prefer date costs ${pts(w)}, Prefer strongly ${pts(2 * w)}.`
			},
			{
				key: 'facilityPreference',
				label: 'Facility preferences',
				unit: 'per level away from 3',
				example: (w) =>
					`A day at a facility rated 1 costs ${pts(2 * w)}, rated 2 costs ${pts(w)}; rated 4 earns ${pts(w)} back, rated 5 earns ${pts(2 * w)}.`
			}
		]
	},
	{
		title: 'Fair shares',
		note: 'Each provider’s days compared with their FTE-scaled share. No-balancing providers are left out.',
		fields: [
			{
				key: 'balanceTotalMonth',
				label: 'Total days, this month',
				unit: 'per tenth of a day',
				example: fairShare
			},
			{
				key: 'balanceTotalRolling',
				label: 'Total days, last 3 months',
				unit: 'per tenth of a day',
				example: fairShare
			},
			{
				key: 'balanceWeekendRolling',
				label: 'Weekend days, last 3 months',
				unit: 'per tenth of a day',
				example: fairShare
			},
			{
				key: 'balanceHolidayRolling',
				label: 'Holidays, last 12 months',
				unit: 'per tenth of a day',
				example: fairShare
			}
		]
	},
	{
		title: 'Weekends',
		fields: [
			{
				key: 'weekendHandoff',
				label: 'Weekend handoffs',
				unit: 'per handoff',
				example: (w) =>
					`Each change of provider at a facility from Friday to Saturday or Saturday to Sunday costs ${pts(w)}.`
			},
			{
				key: 'backToBackWeekends',
				label: 'Back-to-back weekends',
				unit: 'per pair',
				example: (w) => `Working two weekends in a row costs ${pts(w)} each time.`
			},
			{
				key: 'splitWeekend',
				label: 'Split weekends',
				unit: 'per split weekend',
				example: (w) =>
					`The same provider on Friday and Sunday at a facility with someone else on Saturday costs ${pts(w)}, on top of its two handoffs. When a weekend is shared, this keeps the two days together.`
			}
		]
	},
	{
		title: 'Custom rules',
		fields: [
			{
				key: 'adHocRule',
				label: 'Soft custom rules',
				unit: 'per occurrence and strength',
				example: (w) =>
					`Each time a Mild rule is broken costs ${pts(w)}, a Strong one ${pts(2 * w)}. Hard rules are never broken.`
			}
		]
	}
];

export const WEIGHT_KEYS: WeightKey[] = WEIGHT_GROUPS.flatMap((g) => g.fields.map((f) => f.key));

/** Why a typed value can't be saved, or null. */
export function weightProblem(value: unknown): string | null {
	if (typeof value !== 'number' || Number.isNaN(value)) return 'Enter a whole number.';
	if (!Number.isInteger(value)) return 'Whole numbers only.';
	if (value < 0) return 'Cannot be negative.';
	return null;
}

export function sameWeights(a: Weights, b: Weights): boolean {
	return WEIGHT_KEYS.every((k) => a[k] === b[k]);
}
