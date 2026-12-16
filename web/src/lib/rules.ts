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
	SplitWeekend: 'Split weekends (Fri and Sun apart)',
	KeepApart: 'Custom: keep apart',
	Requires: 'Custom: works only with',
	ConsecutiveDays: 'Custom: consecutive days',
	MonthlyLimit: 'Custom: monthly limits',
	NoBalancingSlot: 'No-balancing provider outside their preferences',
	CoveredWith: 'Covered with',
	WeekendCoveredWith: 'Covered with on weekends'
};

export function ruleLabel(rule: string): string {
	return LABELS[rule] ?? rule.replace(/([a-z])([A-Z])/g, '$1 $2');
}
