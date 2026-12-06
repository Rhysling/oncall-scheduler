/**
 * A stored phone number (digits, with a leading + when entered with one) for display. North American numbers
 * read as (406) 555-0101, with +1 kept when it was stored; anything else is shown as stored.
 */
export function formatPhone(phone: string | null | undefined): string {
	if (!phone) return '';
	const m = /^(\+1)?(\d{3})(\d{3})(\d{4})$/.exec(phone);
	if (!m) return phone;
	return `${m[1] ? '+1 ' : ''}(${m[2]}) ${m[3]}-${m[4]}`;
}
