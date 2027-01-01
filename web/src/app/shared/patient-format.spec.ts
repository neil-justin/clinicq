import {
  BOOKING_WINDOW_DAYS,
  bookingReference,
  clinicToday,
  formatAssistantReply,
  formatMoney,
  formatRetryWait,
  maxBookingDate,
  minBookingDate,
  toIsoDate,
} from './patient-format';

describe('patient format helpers', () => {
  it('allows today through the booking window and rejects dates outside it', () => {
    const now = new Date('2026-12-31T16:30:00Z'); // Jan 1, 2027 in Manila
    expect(toIsoDate(minBookingDate(now))).toBe('2027-01-01');
    expect(toIsoDate(maxBookingDate(now))).toBe('2027-03-02');
    expect(BOOKING_WINDOW_DAYS).toBe(60);
  });

  it('uses the clinic calendar near midnight', () => {
    const now = new Date('2026-12-31T15:59:00Z'); // Dec 31, 2026 in Manila
    expect(toIsoDate(clinicToday(now))).toBe('2026-12-31');
  });

  it('formats deposit money and booking references', () => {
    expect(formatMoney(50000)).toContain('500.00');
    expect(bookingReference('abcdef12-3456-7890-abcd-ef1234567890')).toBe('BK-ABCDE');
  });

  it('formats retry waits in readable units', () => {
    expect(formatRetryWait(30)).toBe('30 seconds');
    expect(formatRetryWait(60)).toBe('1 minute');
    expect(formatRetryWait(56952)).toBe('15 hours 50 minutes');
  });

  it('strips markdown markers from assistant replies', () => {
    expect(formatAssistantReply('**Dr. Lim** - `30` minutes')).toBe('Dr. Lim - 30 minutes');
    expect(formatAssistantReply('*Dr. Santos*')).toBe('Dr. Santos');
  });
});
