import createClient, { type Middleware } from 'openapi-fetch';
import type { components, paths } from './schema';

/** Typed client for the OnCall API. `schema.d.ts` is generated from the API's OpenAPI document (`npm run api:fetch`). */
export const api = createClient<paths>({ baseUrl: '' });

export type Schemas = components['schemas'];
export type Provider = Schemas['ProviderRow'];
export type Facility = Schemas['FacilityRow'];
export type Holiday = Schemas['HolidayRow'];
export type Closure = Schemas['ClosureRow'];
export type FtePeriod = Schemas['FtePeriodDto'];
export type ScheduleRow = Schemas['ScheduleRow'];
export type ScheduleDetail = Schemas['ScheduleDetailDto'];
export type Slot = Schemas['SlotDto'];
export type SolveOutcome = Schemas['SolveOutcomeDto'];
export type Conflict = Schemas['ConflictDto'];
export type AuditEntry = Schemas['AssignmentChangeRow'];
export type User = Schemas['UserRow'];
export type UserRole = Schemas['UserRole'];
export type CurrentUser = Schemas['CurrentUser'];
export type Snapshot = Schemas['SnapshotRow'];

/** A failed API call, with the message from the API's ProblemDetails where there is one. */
export class ApiError extends Error {
	constructor(
		readonly status: number,
		message: string
	) {
		super(message);
		this.name = 'ApiError';
	}
}

type Result<T> = { data?: T; error?: unknown; response: Response };

/** Awaits an `api` call and returns its data, or throws an {@link ApiError}. */
export async function call<T>(request: Promise<Result<T>>): Promise<T> {
	const { data, error, response } = await request;
	if (!response.ok) throw new ApiError(response.status, describeError(error, response));
	return data as T;
}

/** The most useful message in a ProblemDetails body. */
export function describeError(
	error: unknown,
	response: { status: number; statusText: string }
): string {
	if (error && typeof error === 'object') {
		const p = error as { title?: string; detail?: string; errors?: Record<string, string[]> };
		if (p.errors) {
			const messages = Object.values(p.errors).flat();
			if (messages.length > 0) return messages.join(' ');
		}
		if (p.detail) return p.detail;
		if (p.title) return p.title;
	}
	if (typeof error === 'string' && error.trim()) return error;
	if (response.status === 401) return 'Your session has ended. Please sign in again.';
	return `The server answered ${response.status} ${response.statusText}.`.replace(' .', '.');
}

/** The message to show for anything thrown by an API call. */
export function messageOf(e: unknown): string {
	if (e instanceof ApiError) return e.message;
	if (e instanceof TypeError) return 'Could not reach the server.';
	return e instanceof Error ? e.message : String(e);
}

let onUnauthorized: () => void = () => {};

/** Called when a call outside /api/auth gets 401, i.e. the session expired; the layout sends the user to sign in. */
export function setUnauthorizedHandler(handler: () => void) {
	onUnauthorized = handler;
}

const sessionWatch: Middleware = {
	onResponse({ request, response }) {
		if (response.status === 401 && !new URL(request.url).pathname.startsWith('/api/auth/'))
			onUnauthorized();
	}
};
api.use(sessionWatch);
