import { describe, expect, it } from 'vitest';
import {
	addDays,
	addMonths,
	dayLabel,
	formatYearMonth,
	isWeekend,
	monthDays,
	monthRange,
	nextMonth,
	parseYearMonth,
	shortDate,
	weekday
} from './dates';

describe('dates', () => {
	it('lists every day of a month, leap years included', () => {
		expect(monthDays(2027, 2)).toHaveLength(28);
		expect(monthDays(2028, 2)).toHaveLength(29);
		expect(monthDays(2027, 1)[0]).toBe('2027-01-01');
		expect(monthRange(2027, 4)).toEqual({ from: '2027-04-01', to: '2027-04-30' });
	});

	it('treats Friday to Sunday as the weekend', () => {
		// 2027-02-05 is a Friday.
		expect(weekday('2027-02-05')).toBe(5);
		expect(
			['2027-02-04', '2027-02-05', '2027-02-06', '2027-02-07', '2027-02-08'].map(isWeekend)
		).toEqual([false, true, true, true, false]);
	});

	it('moves across year boundaries', () => {
		expect(addMonths({ year: 2026, month: 12 }, 1)).toEqual({ year: 2027, month: 1 });
		expect(addMonths({ year: 2027, month: 1 }, -1)).toEqual({ year: 2026, month: 12 });
		expect(nextMonth(new Date(2026, 11, 4))).toEqual({ year: 2027, month: 1 });
		expect(addDays('2026-12-31', 1)).toBe('2027-01-01');
		expect(addDays('2027-03-01', -1)).toBe('2027-02-28');
	});

	it('round-trips year-month text and rejects nonsense', () => {
		expect(formatYearMonth({ year: 2027, month: 2 })).toBe('2027-02');
		expect(parseYearMonth('2027-02')).toEqual({ year: 2027, month: 2 });
		expect(parseYearMonth('2027-13')).toBeNull();
		expect(parseYearMonth(null)).toBeNull();
	});

	it('formats labels', () => {
		expect(dayLabel('2027-02-05')).toBe('Fri 5');
		expect(shortDate('2027-02-05')).toBe('Feb 5, 2027');
	});
});
