import { describe, expect, it } from 'vitest';
import { formatPhone } from './phone.ts';

describe('formatPhone', () => {
	it('formats North American numbers', () => {
		expect(formatPhone('4065550101')).toBe('(406) 555-0101');
		expect(formatPhone('+14065550101')).toBe('+1 (406) 555-0101');
	});

	it('shows other numbers as stored, and nothing for none', () => {
		expect(formatPhone('+442071234567')).toBe('+442071234567');
		expect(formatPhone('5550101')).toBe('5550101');
		expect(formatPhone(null)).toBe('');
	});
});
