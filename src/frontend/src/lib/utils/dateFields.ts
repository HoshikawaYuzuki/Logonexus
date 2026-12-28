export type FieldType = 'date' | 'time' | 'datetime-local';

export function dateDisplay(value: string, type: FieldType): string {
  if (!value) return '';
  if (type === 'time') return value.slice(0, 5);
  const [ymd, hm] = value.split('T');
  return ymd.split('-').reverse().join('/') + (type === 'date' ? '' : ' ' + (hm ?? '').slice(0, 5));
}

export function dateFormat(type: FieldType) {
  return type === 'time' ? 'HH:mm' : type === 'date' ? 'DD/MM/YYYY' : 'DD/MM/YYYY HH:mm';
}

export function maskDate(text: string, type: FieldType): string {
  const format = dateFormat(type);
  const digits = text.replace(/\D/g, '');
  let output = '',
    i = 0;
  for (const c of format) {
    if (i === digits.length) break;
    output += /[a-z]/i.test(c) ? digits[i++] : c;
  }
  return output;
}

export function parseDateField(text: string, type: FieldType, min = '', max = '') {
  const fail = (error: string) => ({ value: '', error });
  if (!text) return fail('');
  if (text.length !== dateFormat(type).length) return fail('Enter ' + dateFormat(type) + '.');
  let value = '';
  if (type !== 'time') {
    const [day, month, year] = text.slice(0, 10).split('/');
    if (
      !/^\d{2}\/\d{2}\/\d{4}$/.test(text.slice(0, 10)) ||
      +year < 1 ||
      +month < 1 ||
      +month > 12 ||
      +day < 1 ||
      +day > new Date(Date.UTC(2000 + (+year % 400), +month, 0)).getUTCDate()
    )
      return fail('Enter a valid day, month and year.');
    value = year + '-' + month + '-' + day;
  }
  if (type !== 'date') {
    const hm = text.slice(-5);
    if (!/^([01]\d|2[0-3]):[0-5]\d$/.test(hm)) return fail('Use a time from 00:00 to 23:59.');
    value += (type === 'time' ? '' : 'T') + hm;
  }
  if (min && value < min.slice(0, value.length))
    return fail('Earliest allowed: ' + dateDisplay(min, type));
  if (max && value > max.slice(0, value.length))
    return fail('Latest allowed: ' + dateDisplay(max, type));
  return { value, error: '' };
}
