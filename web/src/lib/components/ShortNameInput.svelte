<script lang="ts">
	/**
	 * A provider's short name: 2–12 characters, kept in the case it is typed. Unique among providers, ignoring
	 * case (the API checks that).
	 */
	let { value = $bindable('') }: { value: string } = $props();
</script>

<input
	bind:value
	required
	minlength="2"
	maxlength="12"
	size="13"
	autocomplete="off"
	spellcheck="false"
	title="2–12 characters, unique"
/>
