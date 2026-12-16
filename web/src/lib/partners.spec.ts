import { describe, expect, it } from 'vitest';
import { partnersOf, viaPartner } from './partners.ts';

// 2027-02-05 is a Friday, 2027-02-08 a Monday.
const fri = '2027-02-05';
const mon = '2027-02-08';
const weekendCovered = { weekendWithId: 1, weekendFallbackId: 4 };

describe('partnersOf', () => {
	it('gives a linked facility its host every day', () => {
		expect(partnersOf({ coveredWithId: 1 }, mon)).toEqual([1]);
	});

	it('gives a weekend-covered facility its partners on weekends only', () => {
		expect(partnersOf(weekendCovered, fri)).toEqual([1, 4]);
		expect(partnersOf(weekendCovered, mon)).toEqual([]);
		expect(partnersOf({ weekendWithId: 1 }, fri)).toEqual([1]);
	});

	it('gives other facilities none', () => {
		expect(partnersOf({}, fri)).toEqual([]);
		expect(partnersOf(undefined, fri)).toEqual([]);
	});
});

describe('viaPartner', () => {
	const at = (map: Record<number, number>) => (id: number) => map[id];

	it('names the partner whose provider is the one covering', () => {
		expect(viaPartner(weekendCovered, fri, 7, at({ 1: 7, 4: 8 }))).toBe(1);
		expect(viaPartner(weekendCovered, fri, 8, at({ 1: 7, 4: 8 }))).toBe(4);
	});

	it('is undefined for a provider of its own, or on a weekday', () => {
		expect(viaPartner(weekendCovered, fri, 9, at({ 1: 7, 4: 8 }))).toBeUndefined();
		expect(viaPartner(weekendCovered, mon, 7, at({ 1: 7 }))).toBeUndefined();
	});
});
