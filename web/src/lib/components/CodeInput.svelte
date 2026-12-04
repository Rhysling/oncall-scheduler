<script lang="ts">
	/**
	 * A provider or facility code: 2–5 characters, upper case. Letters are upper-cased as they are typed; the
	 * API upper-cases too, so the stored code is upper case whatever reaches it.
	 */
	let { value = $bindable('') }: { value: string } = $props();
</script>

<input
	bind:value={() => value, (v) => (value = v.toUpperCase())}
	required
	minlength="2"
	maxlength="5"
	size="6"
	autocapitalize="characters"
	autocomplete="off"
	spellcheck="false"
	title="2–5 characters, unique, upper case"
/>
