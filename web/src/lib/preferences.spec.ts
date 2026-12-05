import { describe, expect, it } from 'vitest';
import type { Schemas } from './api/client.ts';
import { weeklyRuleFor } from './preferences.ts';

type Rule = Schemas['RuleDto'];

function rule(id: number, preference: number, days: string[], extra: Partial<Rule> = {}): Rule {
	return {
		id,
		type: 'DayOfWeek',
		providerId: 1,
		otherProviderId: null,
		days: days as Rule['days'],
		preference,
		strength: null,
		minDays: null,
		maxDays: null,
		from: null,
		to: null,
		enabled: true,
		note: null,
		...extra
	};
}

// 2027-02-01 is a Monday.
describe('weeklyRuleFor', () => {
	it('matches on weekday and provider', () => {
		const rules = [rule(1, -1, ['Monday'])];
		expect(weeklyRuleFor(rules, 1, '2027-02-01')?.id).toBe(1);
		expect(weeklyRuleFor(rules, 1, '2027-02-02')).toBeNull();
		expect(weeklyRuleFor(rules, 2, '2027-02-01')).toBeNull();
	});

	it('ignores disabled rules and dates outside the rule’s range', () => {
		const rules = [
			rule(1, -1, ['Monday'], { enabled: false }),
			rule(2, 2, ['Monday'], { from: '2027-02-02' }),
			rule(3, 2, ['Monday'], { to: '2027-01-31' })
		];
		expect(weeklyRuleFor(rules, 1, '2027-02-01')).toBeNull();
		expect(weeklyRuleFor(rules, 1, '2027-02-08')?.id).toBe(2);
	});

	it('picks the strongest rule, and the negative one at equal strength', () => {
		const rules = [rule(1, 1, ['Monday']), rule(2, -2, ['Monday']), rule(3, 2, ['Monday'])];
		expect(weeklyRuleFor(rules, 1, '2027-02-01')?.id).toBe(2);
	});
});
