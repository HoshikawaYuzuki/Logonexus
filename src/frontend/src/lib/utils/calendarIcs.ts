import type { CalendarEventDto } from '#lib/api/types.js';

const escapeText = (value: string) =>
  value.replace(/\\/g, '\\\\').replace(/\r?\n/g, '\\n').replace(/;/g, '\\;').replace(/,/g, '\\,');
const utc = (value: string) =>
  new Date(value)
    .toISOString()
    .replace(/[-:]/g, '')
    .replace(/\.\d{3}Z$/, 'Z');
// Fold by UTF-8 octets, including the continuation whitespace (RFC 5545).
function fold(line: string): string {
  const encoder = new TextEncoder();
  let result = '',
    current = '',
    length = 0;
  for (const char of line) {
    const size = encoder.encode(char).length;
    if (length + size > 75) {
      result += current + '\r\n';
      current = ' ';
      length = 1;
    }
    current += char;
    length += size;
  }
  return result + current;
}
export function calendarIcs(events: CalendarEventDto[]): string {
  const lines = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//Logonexus//Calendar//EN',
    'CALSCALE:GREGORIAN'
  ];
  for (const e of events) {
    lines.push(
      'BEGIN:VEVENT',
      'UID:' + e.id + '@logonexus',
      'DTSTAMP:' + utc(e.updatedAt),
      e.allDay ? 'DTSTART;VALUE=DATE:' + utc(e.startAt).slice(0, 8) : 'DTSTART:' + utc(e.startAt),
      e.allDay
        ? 'DTEND;VALUE=DATE:' +
            utc(
              new Date(Math.max(Date.parse(e.endAt), Date.parse(e.startAt) + 86400000)).toISOString()
            ).slice(0, 8)
        : 'DTEND:' + utc(e.endAt),
      'SUMMARY:' + escapeText(e.title)
    );
    if (e.description) lines.push('DESCRIPTION:' + escapeText(e.description));
    if (e.parentEventId) lines.push('RELATED-TO;RELTYPE=PARENT:' + e.parentEventId + '@logonexus');
    lines.push('END:VEVENT');
  }
  return [...lines, 'END:VCALENDAR'].map(fold).join('\r\n') + '\r\n';
}
