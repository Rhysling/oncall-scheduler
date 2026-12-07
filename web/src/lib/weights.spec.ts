import { describe, expect, it } from 'vitest';
import { WEIGHT_GROUPS, WEIGHT_KEYS, sameWeights, weightProblem, type Weights } from './weights';

const defaults: Weights = {
	datePreference: 10,
	facilityPreference: 3,
	balanceTotalMonth: 1,
	balanceTotalRolling: 4,
	balanceWeekendRolling: 3,
	balanceHolidayRolling: 3,
	weekendHandoff: 20,
	backToBackWeekends: 40,
	adHocRule: 10,
	splitWeekend: 60
};

describe('weights', () => {
	it('describes every weight exactly once', () => {
		expect([...WEIGHT_KEYS].sort()).toEqual(Object.keys(defaults).sort());
	});

	it('explains values in points', () => {
		const field = (key: string) =>
			WEIGHT_GROUPS.flatMap((g) => g.fields).find((f) => f.key === key)!;
		expect(field('balanceTotalRolling').example(4)).toContain('costs 40 points');
		expect(field('datePreference').example(10)).toContain('Avoid strongly 20 points');
		expect(field('weekendHandoff').example(1)).toContain('costs 1 point.');
	});

	it('accepts only whole numbers of zero or more', () => {
		expect(weightProblem(0)).toBeNull();
		expect(weightProblem(12)).toBeNull();
		expect(weightProblem(-1)).toMatch(/negative/);
		expect(weightProblem(1.5)).toMatch(/Whole/);
		expect(weightProblem(null)).toMatch(/whole number/);
	});

	it('compares weight sets', () => {
		expect(sameWeights(defaults, { ...defaults })).toBe(true);
		expect(sameWeights(defaults, { ...defaults, adHocRule: 11 })).toBe(false);
	});
});
