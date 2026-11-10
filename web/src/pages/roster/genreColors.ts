export function genreColor(rgb: number): string {
  const safe = Math.max(0, Math.min(0xffffff, Math.trunc(rgb)));
  return `#${safe.toString(16).padStart(6, '0')}`;
}
