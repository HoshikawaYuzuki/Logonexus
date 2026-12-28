import { t } from '#lib/i18n.svelte.js';
export function validationMessage(message: string | null | undefined): string {
  if (!message) return '';
  const translations: Record<string, string> = {
    'Display name cannot be empty.': 'Tên hiển thị không được để trống.',
    'Display name cannot be empty after normalization.': 'Tên hiển thị sau chuẩn hóa không được để trống.',
    'Display name contains invalid path separators, control characters, or unpaired surrogates.': 'Tên hiển thị chứa ký tự đường dẫn hoặc ký tự không hợp lệ.',
    'Display name contains invalid path separators, control characters, or unpaired surrogates after normalization.': 'Tên hiển thị sau chuẩn hóa chứa ký tự không hợp lệ.',
    'Invalid token budget.': 'Ngân sách token không hợp lệ.',
    'Invalid request budget.': 'Ngân sách yêu cầu không hợp lệ.',
    'Value is required.': 'Vui lòng nhập giá trị.',
    'Must be a positive whole integer.': 'Phải là số nguyên dương.',
    'Value must be between 1 and 2,147,483,647.': 'Giá trị phải từ 1 đến 2.147.483.647.'
  };
  if (translations[message]) return t(message, translations[message]);
  const length = /^Display name cannot exceed (\d+) characters\.$/.exec(message);
  if (length) return t(message, `Tên hiển thị không được vượt quá ${length[1]} ký tự.`);
  const budget = /^New (maxTotalTokens|maxRequests) must be >= current limit and used (tokens|requests) \((.+)\)\.$/.exec(message);
  if (budget) return t(message, `Giới hạn ${budget[1] === 'maxRequests' ? 'yêu cầu' : 'token'} mới phải lớn hơn hoặc bằng giới hạn hiện tại và lượng đã dùng (${budget[3]}).`);
  return message;
}
