export type Language = 'vi' | 'en';
let language = $state<Language>('vi');
export function t(en: string, vi: string): string { return language === 'vi' ? vi : en; }
export function getLanguage(): Language { return language; }
export function dateLocale(): string { return language === 'vi' ? 'vi-VN' : 'en-GB'; }
export function setLanguage(value: Language): void {
  language = value;
  if (typeof document !== 'undefined') document.documentElement.lang = value;
  try { localStorage.setItem('logonexus-language', value); } catch { /* Storage may be unavailable. */ }
}
export function initializeLanguage(): void {
  try { setLanguage(localStorage.getItem('logonexus-language') === 'en' ? 'en' : 'vi'); }
  catch { setLanguage('vi'); }
}

export function enumLabel(value: string): string {
 const labels: Record<string,string>={Document:'Tài liệu',DocumentChunk:'Đoạn tài liệu',Task:'Công việc',Note:'Ghi chú',Project:'Dự án',Event:'Sự kiện',CalendarEvent:'Sự kiện lịch',Person:'Người',Concept:'Khái niệm',Organization:'Tổ chức',System:'Hệ thống',Other:'Khác',Decision:'Quyết định',ActionItem:'Việc cần làm',Definition:'Định nghĩa',Constraint:'Ràng buộc',Provisional:'Tạm thời',Conflicted:'Mâu thuẫn',Created:'Đã tạo',Read:'Đã đọc',IndexEmbeddings:'Lập chỉ mục ngữ nghĩa',Pending:'Đang chờ',Queued:'Đang xếp hàng',Running:'Đang chạy',Processing:'Đang xử lý',Completed:'Hoàn tất',Failed:'Thất bại',Cancelled:'Đã hủy',Canceled:'Đã hủy',Active:'Đang hoạt động',Inactive:'Không hoạt động',Healthy:'Hoạt động tốt',Degraded:'Hoạt động hạn chế',Unhealthy:'Không khả dụng',Succeeded:'Thành công',Extracted:'Đã trích xuất',NotStarted:'Chưa bắt đầu',Draft:'Bản nháp',Confirmed:'Đã xác nhận',Rejected:'Đã từ chối',Low:'Thấp',Medium:'Trung bình',High:'Cao',Urgent:'Khẩn cấp',Todo:'Cần làm',InProgress:'Đang làm',Done:'Hoàn thành',Archived:'Đã lưu trữ',Owner:'Chủ sở hữu',Editor:'Người chỉnh sửa',Viewer:'Người xem',User:'Người dùng',Admin:'Quản trị viên'};
 return t(value,labels[value] ?? value);
}
