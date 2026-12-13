/** Hours as people type them: "11000", "11.000", "11,000" and "12,5". Null when it isn't a number above 0. */
export function parseHours(text: string): number | null {
  const typed = text.trim();
  // Groups of three after a separator are thousands in both languages; any other separator is the decimal one.
  const plain = /^[1-9]\d{0,2}([.,\s]\d{3})+$/.test(typed) ? typed.replace(/[.,\s]/g, '') : typed.replace(',', '.');
  const hours = /^\d+(\.\d+)?$/.test(plain) ? Number(plain) : 0;
  return hours > 0 ? hours : null;
}

export type BudgetError = 'budgetHoursInvalid' | 'budgetDatesBoth' | 'budgetDatesOrder';

/** What the API would refuse, said before the request. */
export function budgetError(hours: number | null, from: string, to: string): BudgetError | null {
  if (hours === null) return 'budgetHoursInvalid';
  if (!from !== !to) return 'budgetDatesBoth';
  return to < from ? 'budgetDatesOrder' : null;
}

/** Share of the budget as a percentage, kept inside the meter. */
export const shareOf = (hours: number, budget: number) => Math.min(100, Math.max(0, (hours / budget) * 100));
