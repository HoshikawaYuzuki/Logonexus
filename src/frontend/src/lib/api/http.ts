function notifyIfExpired(path: string, response: Response): void {
  const credentialChallenges = ['/auth/local-login', '/auth/link-google', '/auth/google-register', '/auth/google-registration'];
  if (response.status === 401 && !credentialChallenges.includes(path.split('?')[0]) && typeof window !== 'undefined') {
    window.dispatchEvent(new Event('logonexus:session-expired'));
  }
}

export const API_BASE = '/api';

// Keep this module usable by Node tests as well as the browser.
export function localizedError(message: string): string {
  if (typeof document === 'undefined' || document.documentElement.lang === 'en') return message;
  const messages: Record<string, string> = {
    'Workspace not found.': 'Không tìm thấy không gian làm việc.',
    'Only workspace owners can invite members.': 'Chỉ chủ sở hữu có thể mời thành viên.',
    'Personal workspaces cannot invite members.': 'Không gian cá nhân không thể mời thành viên.',
    'Only workspace owners can invite or manage members.': 'Chỉ chủ sở hữu có thể mời hoặc quản lý thành viên.',
    'Valid member email is required.': 'Vui lòng nhập email thành viên hợp lệ.',
    'User is already a member of this workspace.': 'Người dùng đã là thành viên của không gian này.',
    'Workspace member not found.': 'Không tìm thấy thành viên trong không gian.',
    'Only workspace owners can update workspace settings.': 'Chỉ chủ sở hữu có thể cập nhật cài đặt không gian.',
    'Only workspace owners can delete a workspace.': 'Chỉ chủ sở hữu có thể xóa không gian.',
    'Personal workspaces cannot be deleted.': 'Không thể xóa không gian cá nhân.',
    'Only workspace owners can change member roles.': 'Chỉ chủ sở hữu có thể đổi vai trò thành viên.',
    'Only workspace owners can remove other members.': 'Chỉ chủ sở hữu có thể xóa thành viên khác.',
    "The primary workspace owner's role cannot be changed.": 'Không thể đổi vai trò của chủ sở hữu chính.',
    'The primary workspace owner cannot be removed or leave.': 'Không thể xóa chủ sở hữu chính hoặc rời không gian.',
    'Only workspace owners can configure workspace AI quota limits.': 'Chỉ chủ sở hữu có thể cấu hình giới hạn sử dụng AI.',
    'Workspace AI quota limits must be positive integers.': 'Giới hạn sử dụng AI phải là số nguyên dương.',
    'No verified account found. Ask your teammate to sign in with Google or link Google in Settings first.': 'Không tìm thấy tài khoản đã xác minh. Thành viên cần xác minh email hoặc liên kết Google trong Cài đặt trước.',
    'No verified account found. Ask your teammate to verify their email in Settings first.': 'Không tìm thấy tài khoản đã xác minh. Thành viên cần xác minh email trong Cài đặt trước.',
    'Failed to fetch antiforgery token': 'Không thể xác thực yêu cầu. Vui lòng tải lại trang và thử lại.',
  };
  const prefixes: Record<string, string> = {"Upload failed": "Tải lên thất bại", "Failed to delete document": "Không thể xóa tài liệu", "Failed to rename file": "Không thể đổi tên tệp", "Failed to batch rename files": "Không thể đổi tên hàng loạt tệp", "Failed to get job status": "Không thể tải trạng thái xử lý", "Failed to start processing job": "Không thể bắt đầu xử lý", "Failed to cancel job": "Không thể hủy xử lý", "Failed to update job budget": "Không thể cập nhật ngân sách xử lý", "Failed to retry job": "Không thể thử xử lý lại", "Knowledge extraction failed": "Trích xuất kiến thức thất bại", "Unable to check workspace session.": "Không thể kiểm tra phiên làm việc.", "Unable to refresh workspaces.": "Không thể cập nhật danh sách không gian.", "Unable to refresh AI quota.": "Không thể cập nhật giới hạn sử dụng AI."};
  for (const [en, vi] of Object.entries(prefixes)) {
    if (message === en || message.startsWith(en + " (")) return vi + message.slice(en.length);
  }
  if (messages[message]) return messages[message];
  if (message.startsWith('Request failed')) return message.replace('Request failed', 'Yêu cầu thất bại');
  return message;
}


export interface AntiforgeryTokenResponse {
  token: string;
  headerName: string;
}

export class ApiHttpError extends Error {
  status: number;
  code?: string;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.name = 'ApiHttpError';
    this.status = status;
    this.code = code;
  }
}

export async function readApiErrorInfo(
  res: Response,
  fallback: string
): Promise<{ message: string; code?: string }> {
  try {
    const raw = await res.text();
    if (!raw) return { message: `${localizedError(fallback)} (${res.status})` };
    const parsed = JSON.parse(raw);
    if (parsed && typeof parsed.error === 'string' && parsed.error.trim()) {
      return {
        message: localizedError(parsed.error),
        code: typeof parsed.errorCode === 'string' ? parsed.errorCode : undefined,
      };
    }
    return { message: localizedError(raw) };
  } catch {
    return { message: `${localizedError(fallback)} (${res.status})` };
  }
}

export async function readApiError(res: Response, fallback: string): Promise<string> {
  const info = await readApiErrorInfo(res, fallback);
  return info.message;
}

export async function getAntiforgeryToken(): Promise<AntiforgeryTokenResponse> {
  const res = await fetch(`${API_BASE}/antiforgery/token`, { credentials: 'include' });
  if (!res.ok) throw new Error(localizedError('Failed to fetch antiforgery token'));
  return res.json();
}

export async function fetchWithAntiforgery(
  path: string,
  method: 'POST' | 'PUT' | 'PATCH' | 'DELETE',
  options?: {
    body?: BodyInit;
    jsonBody?: unknown;
    headers?: Record<string, string>;
  }
): Promise<Response> {
  const { token, headerName } = await getAntiforgeryToken();
  const headers: Record<string, string> = {
    [headerName]: token,
    ...options?.headers,
  };

  let body = options?.body;
  if (options?.jsonBody !== undefined) {
    headers['Content-Type'] = headers['Content-Type'] ?? 'application/json';
    body = JSON.stringify(options.jsonBody);
  }

  const response = await fetch(`${API_BASE}${path}`, {
    method,
    credentials: 'include',
    headers,
    body,
  });
  notifyIfExpired(path, response);
  return response;
}

// Generic fetch wrapper with error handling
export async function apiFetch<T>(path: string, options?: RequestInit): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, {
    ...options,
    headers: {
      'Content-Type': 'application/json',
      ...options?.headers,
    },
    credentials: 'include',
  });

  notifyIfExpired(path, res);
  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Request failed (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as T;
}

export async function apiMutate<T>(
  path: string,
  method: 'POST' | 'PUT' | 'PATCH' | 'DELETE',
  options?: {
    body?: BodyInit;
    jsonBody?: unknown;
    headers?: Record<string, string>;
    fallbackError?: string;
  }
): Promise<T> {
  const res = await fetchWithAntiforgery(path, method, {
    body: options?.body,
    jsonBody: options?.jsonBody,
    headers: options?.headers,
  });

  if (!res.ok) {
    const err = await readApiErrorInfo(res, options?.fallbackError ?? `Request failed (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  if (res.status === 204) {
    return undefined as T;
  }

  return (await res.json()) as T;
}
