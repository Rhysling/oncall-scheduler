<script lang="ts">
	import { tick } from 'svelte';
	import { invalidate } from '$app/navigation';
	import { api, call, messageOf } from '#lib/api/client.ts';
	import {
		RULE_TYPES,
		STRENGTHS,
		WEEKDAYS,
		WEEKLY_PREFERENCES,
		blankForm,
		describe,
		formProblem,
		fromForm,
		periodText,
		toForm,
		type Rule,
		type RuleForm,
		type RuleType
	} from '#lib/customRules.ts';
	import { dateLevelLabel } from '#lib/preferences.ts';
	import type { PageProps } from './$types';

	let { data }: PageProps = $props();

	let error = $state('');
	let busy = $state(false);
	/** The rule being added (id 0) or edited, or null when the form is closed. */
	let form = $state<RuleForm | null>(null);
	let formEl = $state<HTMLElement>();

	const names = $derived(new Map(data.providers.map((p) => [p.id, p.name])));
	const nameOf = (id: number | null | undefined) =>
		id == null ? '—' : (names.get(id) ?? `#${id}`);

	/** Rules of each type, ordered by their sentence (so by provider name). */
	const byType = $derived(
		new Map(
			RULE_TYPES.map((t) => [
				t.value,
				data.rules
					.filter((r) => r.type === t.value)
					.map((r) => ({ rule: r, text: describe(r, nameOf) }))
					.sort((a, b) => a.text.localeCompare(b.text))
			])
		)
	);

	const problem = $derived(form ? formProblem(form) : null);
	const typeHelp = $derived(form ? RULE_TYPES.find((t) => t.value === form!.type)?.help : '');
	const uses = $derived({
		other: form?.type === 'KeepApart' || form?.type === 'Requires',
		days: form?.type === 'DayOfWeek' || form?.type === 'KeepApart' || form?.type === 'Requires',
		strength: form?.type !== 'DayOfWeek',
		min: form?.type === 'MonthlyLimit',
		max: form?.type === 'ConsecutiveDays' || form?.type === 'MonthlyLimit'
	});

	async function run(action: () => Promise<unknown>, after?: () => void) {
		busy = true;
		error = '';
		try {
			await action();
			await invalidate('app:rules');
			after?.();
		} catch (e) {
			error = messageOf(e);
		} finally {
			busy = false;
		}
	}

	async function open(next: RuleForm) {
		form = next;
		error = '';
		await tick();
		formEl?.scrollIntoView({ behavior: 'smooth', block: 'start' });
	}

	function save(event: SubmitEvent) {
		event.preventDefault();
		if (!form || problem) return;
		const body = fromForm(form);
		run(
			() =>
				body.id === 0
					? call(api.POST('/api/rules', { body }))
					: call(api.PUT('/api/rules/{id}', { params: { path: { id: body.id } }, body })),
			() => (form = null)
		);
	}

	function toggle(rule: Rule) {
		const body = { ...rule, enabled: !rule.enabled };
		run(() => call(api.PUT('/api/rules/{id}', { params: { path: { id: rule.id } }, body })));
	}

	function remove(rule: Rule) {
		if (!confirm(`Delete this rule?\n\n${describe(rule, nameOf)}`)) return;
		run(
			() => call(api.DELETE('/api/rules/{id}', { params: { path: { id: rule.id } } })),
			() => {
				if (form?.id === rule.id) form = null;
			}
		);
	}

	function toggleDay(day: (typeof WEEKDAYS)[number]['value'], on: boolean) {
		if (!form) return;
		form.days = on ? [...form.days, day] : form.days.filter((d) => d !== day);
	}

	function setDays(days: (typeof WEEKDAYS)[number]['value'][]) {
		if (form) form.days = days;
	}

	function changeType(type: RuleType) {
		if (form) form.type = type;
	}
</script>

<svelte:head>
	<title>Custom rules · OnCall Scheduler</title>
</svelte:head>

<h1>Custom rules</h1>
<p class="muted">
	Standing rules on top of preferences and fair shares. Soft rules (Mild, Strong) add cost each time
	they are broken; Hard rules must hold. A rule can be limited to a period and switched off without
	deleting it.
</p>

{#if error}<p class="error" role="alert">{error}</p>{/if}

{#if form}
	<form class="card editor" bind:this={formEl} onsubmit={save}>
		<h2>{form.id === 0 ? 'Add a rule' : 'Edit rule'}</h2>

		<div class="row fields">
			<label class="field">
				Type
				<select
					value={form.type}
					onchange={(e) => changeType(e.currentTarget.value as RuleType)}
					disabled={form.id !== 0}
				>
					{#each RULE_TYPES as t (t.value)}<option value={t.value}>{t.label}</option>{/each}
				</select>
			</label>
			<p class="muted small help">{typeHelp}</p>
		</div>

		<div class="row fields">
			<label class="field">
				Provider
				<select bind:value={form.providerId}>
					{#if form.type === 'ConsecutiveDays'}
						<option value="">Everyone</option>
					{:else}
						<option value="" disabled>Choose…</option>
					{/if}
					{#each data.providers as p (p.id)}<option value={String(p.id)}>{p.name}</option>{/each}
				</select>
			</label>

			{#if uses.other}
				<label class="field">
					{form.type === 'KeepApart' ? 'Kept apart from' : 'Only when on call with'}
					<select bind:value={form.otherProviderId}>
						<option value="" disabled>Choose…</option>
						{#each data.providers as p (p.id)}
							{#if String(p.id) !== form.providerId}<option value={String(p.id)}>
									{p.name}
								</option>{/if}
						{/each}
					</select>
				</label>
			{/if}

			{#if form.type === 'DayOfWeek'}
				<label class="field">
					Preference
					<select bind:value={form.preference}>
						{#each WEEKLY_PREFERENCES as v (v)}
							<option value={String(v)}>{dateLevelLabel(v)}</option>
						{/each}
					</select>
				</label>
			{/if}

			{#if uses.min}
				<label class="field">
					At least (days)
					<input type="number" min="0" max="31" bind:value={form.minDays} class="num-input" />
				</label>
			{/if}
			{#if uses.max}
				<label class="field">
					{form.type === 'ConsecutiveDays' ? 'At most (days in a row)' : 'At most (days)'}
					<input
						type="number"
						min={form.type === 'ConsecutiveDays' ? 1 : 0}
						max="31"
						bind:value={form.maxDays}
						class="num-input"
					/>
				</label>
			{/if}

			{#if uses.strength}
				<label class="field">
					Strength
					<select bind:value={form.strength}>
						{#each STRENGTHS as s (s.value)}
							<option value={s.value} title={s.help}>{s.label}</option>
						{/each}
					</select>
				</label>
			{/if}
		</div>

		{#if uses.days}
			<fieldset>
				<legend class="small muted">
					{form.type === 'DayOfWeek' ? 'Weekdays' : 'Only on these weekdays (none = every day)'}
				</legend>
				<div class="row">
					{#each WEEKDAYS as w (w.value)}
						<label class="day">
							<input
								type="checkbox"
								checked={form.days.includes(w.value)}
								onchange={(e) => toggleDay(w.value, e.currentTarget.checked)}
							/>
							{w.short}
						</label>
					{/each}
					<button
						type="button"
						class="link small"
						onclick={() => setDays(['Monday', 'Tuesday', 'Wednesday', 'Thursday'])}
					>
						Mon–Thu
					</button>
					<button
						type="button"
						class="link small"
						onclick={() => setDays(['Friday', 'Saturday', 'Sunday'])}
					>
						Fri–Sun
					</button>
					<button type="button" class="link small" onclick={() => setDays([])}>None</button>
				</div>
			</fieldset>
		{/if}

		<div class="row fields">
			<label class="field">From (optional) <input type="date" bind:value={form.from} /></label>
			<label class="field">
				Through (optional) <input type="date" bind:value={form.to} min={form.from} />
			</label>
			<label class="field grow">Note <input bind:value={form.note} /></label>
			<label class="row small check">
				<input type="checkbox" bind:checked={form.enabled} /> On
			</label>
		</div>

		<p class="preview">
			{#if problem}
				<span class="muted">{problem}</span>
			{:else}
				<strong>{describe(fromForm(form), nameOf)}</strong>
				{#if form.type !== 'DayOfWeek'}<span class="badge" class:bad={form.strength === 'Hard'}>
						{form.strength}
					</span>{/if}
				{#if periodText(fromForm(form))}<span class="muted small">
						{periodText(fromForm(form))}
					</span>{/if}
			{/if}
		</p>

		<div class="row">
			<button class="primary" type="submit" disabled={busy || problem != null}>
				{form.id === 0 ? 'Add rule' : 'Save'}
			</button>
			<button type="button" onclick={() => (form = null)}>Cancel</button>
		</div>
	</form>
{/if}

{#each RULE_TYPES as t (t.value)}
	{@const rows = byType.get(t.value) ?? []}
	<section>
		<div class="row section-head">
			<h2>{t.label}</h2>
			<button
				class="small"
				onclick={() => open(blankForm(t.value))}
				disabled={busy || data.providers.length === 0}
			>
				Add
			</button>
		</div>
		<p class="muted small">{t.help}</p>
		{#if rows.length > 0}
			<div class="table-scroll">
				<table class="rules">
					<thead>
						<tr><th>On</th><th>Rule</th><th>Strength</th><th>Applies</th><th>Note</th><th></th></tr>
					</thead>
					<tbody>
						{#each rows as { rule, text } (rule.id)}
							<tr class:off={!rule.enabled} class:editing={form?.id === rule.id}>
								<td>
									<input
										type="checkbox"
										checked={rule.enabled}
										disabled={busy}
										aria-label="Rule on: {text}"
										onchange={() => toggle(rule)}
									/>
								</td>
								<td>{text}</td>
								<td>
									{#if rule.type === 'DayOfWeek'}
										{@const hard = Math.abs(rule.preference ?? 0) === 3}
										<span
											class="badge"
											class:bad={hard}
											title="Set by the weekly rule's preference; weighed like a date preference"
										>
											{hard ? 'Hard' : 'Soft'}
										</span>
									{:else}
										<span class="badge" class:bad={rule.strength === 'Hard'}>{rule.strength}</span>
									{/if}
								</td>
								<td class="small">{periodText(rule) || 'Always'}</td>
								<td class="small">{rule.note ?? ''}</td>
								<td class="actions">
									<button class="small" onclick={() => open(toForm(rule))} disabled={busy}>
										Edit
									</button>
									<button class="small danger" onclick={() => remove(rule)} disabled={busy}>
										Delete
									</button>
								</td>
							</tr>
						{/each}
					</tbody>
				</table>
			</div>
		{:else}
			<p class="muted small none">None yet.</p>
		{/if}
	</section>
{/each}

<style>
	.editor {
		max-width: 900px;
		margin-bottom: 1.5rem;
		display: flex;
		flex-direction: column;
		gap: 0.75rem;
		scroll-margin-top: 1rem;
	}

	.editor h2 {
		margin: 0;
	}

	.fields {
		align-items: flex-end;
		gap: 0.75rem;
	}

	.help {
		flex: 1;
		margin: 0 0 0.4rem;
		min-width: 16rem;
	}

	.grow {
		flex: 1;
		min-width: 12rem;
	}

	.num-input {
		width: 6rem;
	}

	.check {
		padding-bottom: 0.4rem;
	}

	fieldset {
		border: 1px solid var(--border);
		border-radius: var(--radius);
		padding: 0.4rem 0.75rem 0.6rem;
		margin: 0;
	}

	.day {
		display: flex;
		align-items: center;
		gap: 0.2rem;
		margin-right: 0.4rem;
	}

	.preview {
		display: flex;
		gap: 0.6rem;
		align-items: center;
		margin: 0;
		padding: 0.5rem 0.75rem;
		background: var(--accent-soft);
		border-radius: var(--radius);
		min-height: 2.4rem;
	}

	section {
		margin-bottom: 1.25rem;
	}

	.section-head h2 {
		margin: 0.5rem 0 0;
	}

	.section-head button {
		margin-top: 0.5rem;
	}

	section > p.small {
		margin: 0.25rem 0 0.5rem;
	}

	.none {
		font-style: italic;
	}

	table.rules {
		min-width: 700px;
	}

	tr.off td {
		color: var(--muted);
	}

	tr.off td:nth-child(2) {
		text-decoration: line-through;
	}

	tr.editing td {
		background: var(--accent-soft);
	}

	.actions {
		white-space: nowrap;
	}

	button.small {
		font-size: 0.85rem;
		padding: 0.15rem 0.6rem;
	}
</style>
