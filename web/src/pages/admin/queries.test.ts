import { describe, expect, it } from 'vitest';
import { accountsUrl, booksUrl, transactionsUrl } from './queries';
import { validateHourlyPrice, validateRuleSet } from './validation';
import type { RuleSetForm } from './types';

describe('admin API queries and policy forms', () => {
  it('builds exact paged admin requests', () => {
    expect(transactionsUrl('Charge', 30)).toBe('/admin/finance/transactions?skip=30&take=30&kind=Charge');
    expect(booksUrl(30)).toBe('/admin/books?skip=30&take=30');
    expect(accountsUrl('  nora  ', 30)).toBe('/admin/accounts?skip=30&take=30&search=nora');
  });

  it('validates rule bounds and decimal prices without accepting extra precision', () => {
    const form: RuleSetForm = {
      cancellationDeadlineMinutes: '60',
      refundMode: 'RefundOnCancellation',
      refundPercent: '50',
      refundCompletionHours: '24',
    };
    expect(validateRuleSet(form)).toEqual({});
    expect(validateRuleSet({ ...form, refundPercent: '101' })).toHaveProperty('refundPercent');
    expect(validateHourlyPrice('12.50')).toBeNull();
    expect(validateHourlyPrice('12.505')).toContain('two decimal');
  });
});
