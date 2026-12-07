import { describe, expect, it } from 'vitest';
import { closureDates, closureRuns, MAX_CLOSURE_DAYS } from './closures.ts';
import { addDays } from './dates.ts';

describe('closureDates', () => {
	it('is one day when Through is empty or the same day', () => {
		expect(closureDates('2027-03-10', '')).toEqual(['2027-03-10']);
		expect(closureDates('2027-03-10', '2027-03-10')).toEqual(['2027-03-10']);
	});

	it('includes both ends and crosses months and leap days', () => {
		expect(closureDates('2028-02-27', '2028-03-01')).toEqual([
			'2028-02-27',
			'2028-02-28',
			'2028-02-29',
			'2028-03-01'
		]);
	});

	it('refuses a backwards or overlong range', () => {
		expect(() => closureDates('2027-03-10', '2027-03-09')).toThrow(/before/);
		expect(closureDates('2027-01-01', addDays('2027-01-01', MAX_CLOSURE_DAYS - 1))).toHaveLength(
			MAX_CLOSURE_DAYS
		);
		expect(() => closureDates('2027-01-01', addDays('2027-01-01', MAX_CLOSURE_DAYS))).toThrow(
			/at most/
		);
	});
});

describe('closureRuns', () => {
	it('joins consecutive days with the same facility and reason', () => {
		const runs = closureRuns([
			{ facilityId: 1, date: '2027-03-11', reason: 'Remodel' },
			{ facilityId: 1, date: '2027-03-10', reason: 'Remodel' },
			{ facilityId: 1, date: '2027-03-12', reason: 'Remodel' },
			{ facilityId: 2, date: '2027-03-11', reason: 'Remodel' },
			{ facilityId: 1, date: '2027-03-14', reason: 'Remodel' },
			{ facilityId: 1, date: '2027-03-15', reason: null }
		]);
		expect(runs.map((r) => [r.facilityId, r.from, r.through, r.reason, r.dates.length])).toEqual([
			[1, '2027-03-10', '2027-03-12', 'Remodel', 3],
			[2, '2027-03-11', '2027-03-11', 'Remodel', 1],
			[1, '2027-03-14', '2027-03-14', 'Remodel', 1],
			[1, '2027-03-15', '2027-03-15', null, 1]
		]);
	});
});
