// Plain-language names for the scoring rules the API reports (OnCall.Domain.Scoring.RuleNames).

const LABELS: Record<string, string> = {
	FacilityPreference: 'Facility preferences',
	AvoidedDate: 'Dates providers would rather avoid',
	MissedPreferredDate: 'Dates providers wanted but didn’t get',
	BalanceTotalMonth: 'Fair share of days this month',
	BalanceTotalRolling: 'Fair share of days, 3 months',
	BalanceWeekendRolling: 'Fair share of weekend days, 3 months',
	BalanceHolidayRolling: 'Fair share of holidays, 12 months',
	WeekendHandoff: 'Weekend handoffs between providers',
	BackToBackWeekends: 'Back-to-back weekends',
	KeepApart: 'Custom: keep apart',
	Requires: 'Custom: works only with',
	ConsecutiveDays: 'Custom: consecutive days',
	MonthlyLimit: 'Custom: monthly limits'
};

export function ruleLabel(rule: string): string {
	return LABELS[rule] ?? rule.replace(/([a-z])([A-Z])/g, '$1 $2');
}

/**
 * Rules whose cost is shown on the grid's cells. Facility preference costs are left out: at the default
 * preference every assignment carries the same cost, so a badge on every cell would say nothing.
 */
export function showsOnCell(rule: string): boolean {
	return rule !== 'FacilityPreference';
}
