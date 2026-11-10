import type { RuleSetForm } from './types';

export function validateRuleSet(form: RuleSetForm): Record<string, string> {
  const errors: Record<string, string> = {};
  const deadline = Number(form.cancellationDeadlineMinutes);
  const percent = Number(form.refundPercent);
  const hours = Number(form.refundCompletionHours);
  if (!form.cancellationDeadlineMinutes.trim() || !Number.isInteger(deadline) || deadline < 0 || deadline > 525_600) {
    errors.cancellationDeadlineMinutes = 'Enter a whole number from 0 to 525600.';
  }
  if (!form.refundPercent.trim() || !Number.isInteger(percent) || percent < 0 || percent > 100) {
    errors.refundPercent = 'Enter a whole number from 0 to 100.';
  }
  if (!form.refundCompletionHours.trim() || !Number.isInteger(hours) || hours < 0 || hours > 8760) {
    errors.refundCompletionHours = 'Enter a whole number from 0 to 8760.';
  }
  return errors;
}

export function validateHourlyPrice(value: string): string | null {
  if (!/^(?:\d+)(?:\.\d{1,2})?$/.test(value.trim())) {
    return 'Enter a non-negative price with at most two decimal places.';
  }
  if (!Number.isFinite(Number(value)) || Number(value) > 9_999_999_999.99) {
    return 'Price is outside the supported range.';
  }
  return null;
}
