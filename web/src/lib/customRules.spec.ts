import { describe as group, expect, it } from 'vitest';
import {
	blankForm,
	daysText,
	describe,
	formProblem,
	fromForm,
	toForm,
	type Rule
} from './customRules.ts';

const names: Record<number, string> = { 1: 'Dr Adams', 2: 'Dr Baker' };
const nameOf = (id: number | null | undefined) => (id == null ? '—' : names[id]);

function rule(extra: Partial<Rule>): Rule {
	return {
		id: 1,
		type: 'DayOfWeek',
		providerId: 1,
		otherProviderId: null,
		days: null,
		preference: null,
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

group('daysText', () => {
	it('collapses runs of three or more and keeps pairs', () => {
		expect(daysText(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'])).toBe('Mon–Fri');
		expect(daysText(['Friday', 'Saturday', 'Sunday'])).toBe('Fri–Sun');
		expect(daysText(['Monday', 'Wednesday'])).toBe('Mon, Wed');
		expect(daysText(['Saturday', 'Sunday', 'Monday'])).toBe('Mon, Sat, Sun');
		expect(daysText(null)).toBe('every day');
	});
});

group('describe', () => {
	it('reads each type as a sentence', () => {
		expect(describe(rule({ preference: -1, days: ['Monday'] }), nameOf)).toBe(
			'Dr Adams: Avoid on Mon'
		);
		expect(
			describe(
				rule({ type: 'KeepApart', otherProviderId: 2, days: ['Saturday', 'Sunday'] }),
				nameOf
			)
		).toBe('Dr Adams and Dr Baker not on call the same day (Sat, Sun)');
		expect(describe(rule({ type: 'Requires', otherProviderId: 2 }), nameOf)).toBe(
			'Dr Adams on call only when Dr Baker is also on call'
		);
		expect(describe(rule({ type: 'ConsecutiveDays', providerId: null, maxDays: 3 }), nameOf)).toBe(
			'Everyone: at most 3 days in a row'
		);
		expect(describe(rule({ type: 'MonthlyLimit', minDays: 2, maxDays: 6 }), nameOf)).toBe(
			'Dr Adams: 2 to 6 days a month'
		);
		expect(describe(rule({ type: 'MonthlyLimit', maxDays: 6 }), nameOf)).toBe(
			'Dr Adams: at most 6 days a month'
		);
	});
});

group('form', () => {
	it('sends only the fields the type uses', () => {
		const f = { ...blankForm('ConsecutiveDays'), maxDays: '4', otherProviderId: '2', minDays: '1' };
		const dto = fromForm(f);
		expect(dto).toMatchObject({ providerId: null, maxDays: 4, strength: 'Strong' });
		expect(dto.otherProviderId).toBeNull();
		expect(dto.minDays).toBeNull();
		expect(dto.days).toBeNull();
	});

	it('takes day counts as the number inputs hold them (number, empty string or null)', () => {
		const f = { ...blankForm('MonthlyLimit'), providerId: '1', minDays: 2, maxDays: null };
		expect(formProblem(f)).toBeNull();
		expect(fromForm(f)).toMatchObject({ minDays: 2, maxDays: null });
		expect(formProblem({ ...f, minDays: null, maxDays: '' })).toBe(
			'Enter a minimum, a maximum, or both.'
		);
		expect(formProblem({ ...f, minDays: 7, maxDays: 3 })).toBe('The minimum is above the maximum.');
		expect(formProblem({ ...blankForm('ConsecutiveDays'), maxDays: 3 })).toBeNull();
		expect(formProblem({ ...blankForm('ConsecutiveDays'), maxDays: 0 })).toBe(
			'Enter a maximum of at least 1 day.'
		);
	});

	it('round-trips a rule through the form', () => {
		const r = rule({
			type: 'KeepApart',
			otherProviderId: 2,
			strength: 'Hard',
			days: ['Friday', 'Saturday'],
			from: '2027-01-01',
			note: 'x'
		});
		expect(fromForm(toForm(r))).toEqual(r);
	});

	it('says what is missing', () => {
		expect(formProblem(blankForm('KeepApart'))).toBe('Choose a provider.');
		expect(formProblem({ ...blankForm('KeepApart'), providerId: '1', otherProviderId: '1' })).toBe(
			'Choose two different providers.'
		);
		expect(formProblem({ ...blankForm('DayOfWeek'), providerId: '1' })).toBe(
			'Choose at least one weekday.'
		);
		expect(formProblem({ ...blankForm('ConsecutiveDays'), maxDays: '3' })).toBeNull();
		expect(
			formProblem({ ...blankForm('MonthlyLimit'), providerId: '1', minDays: '5', maxDays: '2' })
		).toBe('The minimum is above the maximum.');
	});
});
