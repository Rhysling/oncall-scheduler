import { MediaQuery } from 'svelte/reactivity';

/**
 * Phone-sized screens (an iPhone 12 Pro Max in portrait is 428 CSS px wide). Pages whose wide grids
 * can't fit swap to a one-provider or one-day-at-a-time layout when this matches. Keep the width in
 * step with the `max-width: 640px` media queries in the CSS.
 */
export const phone = new MediaQuery('max-width: 640px');
