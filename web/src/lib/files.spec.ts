import { describe, expect, it } from 'vitest';
import { formatSize } from './files.ts';

describe('formatSize', () => {
	it('uses B, KB and MB', () => {
		expect(formatSize(512)).toBe('512 B');
		expect(formatSize(348160)).toBe('340 KB');
		expect(formatSize(2.4 * 1024 * 1024)).toBe('2.4 MB');
		expect(formatSize(25 * 1024 * 1024)).toBe('25 MB');
	});
});
