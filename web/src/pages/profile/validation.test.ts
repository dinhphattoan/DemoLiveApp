import { describe, expect, it } from 'vitest';
import { validateProfile } from './validation';

describe('profile validation', () => {
  it('requires a name and a valid non-future date of birth', () => {
    expect(validateProfile({ name: ' ', dateOfBirth: '' }, '2026-11-20')).toEqual({
      name: 'Enter your name.',
      dateOfBirth: 'Enter your date of birth.',
    });
    expect(validateProfile({ name: 'Mina', dateOfBirth: '2026-11-21' }, '2026-11-20'))
      .toEqual({ dateOfBirth: 'Date of birth cannot be in the future.' });
    expect(validateProfile({ name: 'Mina', dateOfBirth: '2000-02-29' }, '2026-11-20')).toEqual({});
  });
});
