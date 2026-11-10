export type EditableProfile = {
  name: string;
  dateOfBirth: string;
};

export function validateProfile(profile: EditableProfile, todayUtc = new Date().toISOString().slice(0, 10)): Record<string, string> {
  const errors: Record<string, string> = {};
  if (!profile.name.trim()) errors.name = 'Enter your name.';
  if (!profile.dateOfBirth) errors.dateOfBirth = 'Enter your date of birth.';
  else if (profile.dateOfBirth > todayUtc) errors.dateOfBirth = 'Date of birth cannot be in the future.';
  return errors;
}
