Questions the plan leaves open
These change how the solver model is built, so they need answers before building it:

1. Is it one provider per facility per day, or one provider per day covering every facility? Can one provider cover two facilities on the same day?

It is one provider per facility per day. A provider does not cover more than one facility simultaneously.

2. Is the backup provider chosen by the solver and held to the same rules, or entered by hand?

The backup provider is entered by hand. The solver does not choose this.

3. If a holiday falls on a weekend, does it count toward both the holiday and the weekend balance?

Holidays will only apply to weekdays. For example, if Christmas Day falls on a Sunday then the holiday would be recorded as Monday December 26.

4. Should balancing be by raw day counts, or adjusted for part-time providers?

We should build in an ability to treat a provider as part-time and weight coverage rules appropriately.

5. Facility preferences bottom out at 0 ("cannot"), but date preferences run down to "forbidden." Should both use the same scale?

Use the same scale at the bottom: so a provider cannot be assigned a particular facility or date.
On the up side there should be a weight that means a provider *must* be assigned a date.
The top Facility weight for a provider should increase likelihood of assignment there but not
force assignment (unless that is the only eligible facility for the provider).

6. Will providers ever enter their own preferences, or only the administrator?

This feature may be added in the future but not now.