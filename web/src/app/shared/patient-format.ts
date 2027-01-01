export const CLINIC_TIME_ZONE = 'Asia/Manila';
export const BOOKING_WINDOW_DAYS = 60;
export const DEPOSIT_CENTAVOS = 50000;

const dayFormat = new Intl.DateTimeFormat('en-CA', {
  timeZone: CLINIC_TIME_ZONE,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
});

const timeFormat = new Intl.DateTimeFormat('en-GB', {
  timeZone: CLINIC_TIME_ZONE,
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

/** Calendar date in the clinic time zone, represented at local midnight for the datepicker. */
export function clinicToday(now = new Date()): Date {
  const parts = dayFormat.formatToParts(now);
  const part = (type: Intl.DateTimeFormatPartTypes) =>
    Number(parts.find((item) => item.type === type)?.value ?? 0);
  return new Date(part('year'), part('month') - 1, part('day'));
}

export function addDays(date: Date, days: number): Date {
  const next = new Date(date);
  next.setDate(next.getDate() + days);
  return next;
}

export function minBookingDate(now = new Date()): Date {
  return clinicToday(now);
}

export function maxBookingDate(now = new Date()): Date {
  return addDays(clinicToday(now), BOOKING_WINDOW_DAYS);
}

/** yyyy-MM-dd in the browser-local calendar used by the datepicker Date object. */
export function toIsoDate(date: Date): string {
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, '0');
  const day = String(date.getDate()).padStart(2, '0');
  return `${year}-${month}-${day}`;
}

export function fromIsoDate(value: string): Date | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) return null;
  const date = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]));
  return Number.isNaN(date.getTime()) ? null : date;
}

export function formatClinicDate(value: string | Date): string {
  const date = typeof value === 'string' ? new Date(value) : value;
  return new Intl.DateTimeFormat('en-US', {
    timeZone: CLINIC_TIME_ZONE,
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  }).format(date);
}

export function formatDateOnly(date: Date): string {
  return new Intl.DateTimeFormat('en-US', {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  }).format(date);
}

export function formatClinicTime(value: string | Date): string {
  const date = typeof value === 'string' ? new Date(value) : value;
  return timeFormat.format(date);
}

export function formatMoney(centavos: number | string): string {
  const amount = Number(centavos) / 100;
  return new Intl.NumberFormat('en-PH', {
    style: 'currency',
    currency: 'PHP',
    minimumFractionDigits: 2,
  }).format(amount);
}

export function bookingReference(bookingId: string): string {
  return `BK-${bookingId.replace(/-/g, '').slice(0, 5).toUpperCase()}`;
}

/** Formats a Retry-After wait in whole, human-readable units. */
export function formatRetryWait(seconds: number | null | undefined): string {
  const wait = Math.max(1, Math.ceil(seconds ?? 60));
  if (wait < 60) return `${wait} second${wait === 1 ? '' : 's'}`;
  const minutes = Math.ceil(wait / 60);
  if (minutes < 60) return `${minutes} minute${minutes === 1 ? '' : 's'}`;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  const hourText = `${hours} hour${hours === 1 ? '' : 's'}`;
  return rest === 0 ? hourText : `${hourText} ${rest} minute${rest === 1 ? '' : 's'}`;
}

/** Strips common Markdown markers so assistant replies read cleanly as plain chat text. */
export function formatAssistantReply(text: string): string {
  return text
    .replace(/\*\*\*(.+?)\*\*\*/g, '$1')
    .replace(/\*\*(.+?)\*\*/g, '$1')
    .replace(/\*(.+?)\*/g, '$1')
    .replace(/__(.+?)__/g, '$1')
    .replace(/_([^_]+)_/g, '$1')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\u202F/g, ' ');
}
