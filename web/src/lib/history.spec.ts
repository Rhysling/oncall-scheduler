import { describe, expect, it } from 'vitest';
import { coverageByMonth, fteGaps, monthsBetween } from './history';

describe('history', () => {
	it('lists the months between two months, across a year end', () => {
		expect(monthsBetween({ year: 2026, month: 11 }, { year: 2027, month: 2 })).toEqual([
			{ year: 2026, month: 11 },
			{ year: 2026, month: 12 },
			{ year: 2027, month: 1 },
			{ year: 2027, month: 2 }
		]);
	});

	it('counts needed facility-days, leaving out closed days and days outside open dates', () => {
		const [feb] = coverageByMonth(
			[{ year: 2027, month: 2 }],
			[
				{ id: 1 },
				{ id: 2, activeFrom: '2027-02-15' } // open 14 days in February
			],
			[{ facilityId: 1, date: '2027-02-03' }],
			[
				{ facilityId: 1, date: '2027-02-01', providerId: 7 },
				{ facilityId: 2, date: '2027-02-20', providerId: 8 },
				{ facilityId: 2, date: '2027-02-01', providerId: 8 } // before it opened: covered, not needed
			]
		);
		expect(feb.needed).toBe(27 + 14);
		expect(feb.covered).toBe(3);
		expect(feb.missing).toBe(27 + 14 - 2);
	});

	it('finds history outside a provider’s FTE periods', () => {
		const fte = new Map([
			[7, [{ from: '2026-03-01', to: null, ftePercent: 100 }]],
			[8, [{ from: '2026-01-01', to: '2026-12-31', ftePercent: 0 }]]
			// 9 has no periods: always active
		]);
		const coverage = [
			{ facilityId: 1, date: '2026-02-10', providerId: 7 },
			{ facilityId: 1, date: '2026-02-01', providerId: 7 },
			{ facilityId: 1, date: '2026-03-01', providerId: 7 },
			{ facilityId: 1, date: '2026-05-05', providerId: 8 },
			{ facilityId: 1, date: '2026-05-06', providerId: 9 }
		];
		expect(fteGaps(coverage, fte)).toEqual([
			{ providerId: 7, days: 2, first: '2026-02-01', last: '2026-02-10' },
			{ providerId: 8, days: 1, first: '2026-05-05', last: '2026-05-05' }
		]);
	});
});
