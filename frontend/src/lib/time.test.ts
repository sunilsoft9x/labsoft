import { describe, expect, it } from 'vitest';
import { formatDueCountdown, formatIstDateTime } from './time';

describe('IST time and countdown helpers', () => {
  it('formats UTC instants in Asia/Kolkata IST', () => {
    // 2026-12-10T04:30:00Z is 10:00 AM IST (+05:30)
    const formatted = formatIstDateTime('2026-12-10T04:30:00Z');
    expect(formatted).toContain('10 Dec 2026');
    expect(formatted).toContain('10:00');
    expect(formatted).toContain('IST');
    expect(formatIstDateTime(null)).toBe('—');
  });

  it('computes countdowns before and after due time', () => {
    const now = Date.parse('2026-12-10T05:00:00Z');
    const dueSoon = formatDueCountdown('2026-12-10T05:15:30Z', now);
    expect(dueSoon).toEqual({
      label: 'Due in 15m 30s',
      isOverdue: false,
      isDueSoon: true,
    });

    const dueLater = formatDueCountdown('2026-12-10T07:30:00Z', now);
    expect(dueLater).toEqual({
      label: 'Due in 2h 30m',
      isOverdue: false,
      isDueSoon: false,
    });

    const overdue = formatDueCountdown('2026-12-10T04:45:00Z', now);
    expect(overdue).toEqual({
      label: 'Overdue by 15m 0s',
      isOverdue: true,
      isDueSoon: false,
    });
  });
});
