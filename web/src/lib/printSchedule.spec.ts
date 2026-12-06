import { describe, expect, it } from 'vitest';
import type { AuditEntry, Facility, Provider, Slot } from '#lib/api/client.ts';
import { calendarWeeks, dayLines, revision } from './printSchedule';

const facility = (id: number, code: string, extra: Partial<Facility> = {}): Facility => ({
	id,
	name: `Facility ${code}`,
	code,
	activeFrom: null,
	activeTo: null,
	notes: null,
	...extra
});
const provider = (id: number, shortName: string): Provider => ({
	id,
	name: shortName,
	shortName,
	notes: null,
	noBalancing: false
});
const slot = (facilityId: number, date: string, providerId: number): Slot => ({
	facilityId,
	date,
	providerId,
	backupProviderId: null,
	pinned: false
});
let nextId = 1;
const entry = (
	field: string,
	changedAt: string,
	edit: Partial<AuditEntry> = {},
	changedBy = 'sarah'
): AuditEntry => ({
	id: nextId++,
	scheduleId: 1,
	facilityId: field === 'provider' || field === 'backup' ? 1 : null,
	date: field === 'provider' || field === 'backup' ? '2026-10-01' : null,
	field,
	oldProviderId: null,
	newProviderId: null,
	changedAt,
	changedBy,
	reason: null,
	...edit
});

describe('calendarWeeks', () => {
	it('starts October 2026 on Thursday and fills five weeks', () => {
		const weeks = calendarWeeks(2026, 10);
		expect(weeks).toHaveLength(5);
		expect(weeks[0]).toEqual([null, null, null, null, '2026-10-01', '2026-10-02', '2026-10-03']);
		expect(weeks[4]).toEqual([
			'2026-10-25',
			'2026-10-26',
			'2026-10-27',
			'2026-10-28',
			'2026-10-29',
			'2026-10-30',
			'2026-10-31'
		]);
	});

	it('uses six weeks when the month needs them', () => {
		expect(calendarWeeks(2026, 8)).toHaveLength(6); // starts Saturday, 31 days
	});
});

describe('dayLines', () => {
	const facilities = [
		facility(1, 'SEO'),
		facility(2, 'AH'),
		facility(3, 'BJC', { activeTo: '2026-10-01' })
	];
	const providers = [provider(10, 'Fouke'), provider(11, 'Alali')];

	it('lists facilities by code, with a dash where coverage is needed but missing', () => {
		const lines = dayLines(
			['2026-10-01'],
			[slot(1, '2026-10-01', 11), slot(2, '2026-10-01', 10)],
			facilities,
			providers,
			[]
		);
		expect(lines.get('2026-10-01')).toEqual([
			{ facility: 'AH', provider: 'Fouke' },
			{ facility: 'BJC', provider: null },
			{ facility: 'SEO', provider: 'Alali' }
		]);
	});

	it('leaves out facilities that are closed or not open that day', () => {
		const lines = dayLines(['2026-10-02'], [slot(2, '2026-10-02', 10)], facilities, providers, [
			{ facilityId: 1, date: '2026-10-02', reason: 'Closed' }
		]);
		expect(lines.get('2026-10-02')).toEqual([{ facility: 'AH', provider: 'Fouke' }]);
	});
});

describe('revision', () => {
	it('is null without edits; imports and the move to history do not count', () => {
		expect(revision([])).toBeNull();
		expect(
			revision([
				entry('import', '2026-10-01T10:00:00.000Z'),
				entry('history', '2026-11-01T10:00:00.000Z')
			])
		).toBeNull();
	});

	it('counts one action that changed two linked facilities once', () => {
		const change = { date: '2026-10-05', oldProviderId: 10, newProviderId: 11 };
		const r = revision([
			entry('provider', '2026-10-05T10:00:00.100Z', { ...change, facilityId: 2 }),
			entry('provider', '2026-10-05T10:00:00.120Z', { ...change, facilityId: 1 }),
			entry('backup', '2026-10-06T09:00:00.000Z'),
			entry('provider', '2026-10-07T09:00:00.000Z', {}, 'admin')
		]);
		expect(r).toEqual({
			number: 3,
			lastChangedAt: '2026-10-07T09:00:00.000Z',
			lastChangedBy: 'admin'
		});
	});

	it('counts quick edits to different days separately', () => {
		const r = revision([
			entry('provider', '2027-01-05T19:16:46.452Z', {
				facilityId: 1,
				date: '2027-01-05',
				oldProviderId: 5,
				newProviderId: 2
			}),
			entry('provider', '2027-01-05T19:16:46.573Z', {
				facilityId: 2,
				date: '2027-01-06',
				oldProviderId: 2,
				newProviderId: 3
			})
		]);
		expect(r?.number).toBe(2);
	});
});
