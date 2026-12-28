function formatLocalDate(date: Date): string {
  const y = date.getFullYear();
  const m = String(date.getMonth() + 1).padStart(2, '0');
  const d = String(date.getDate()).padStart(2, '0');
  return `${y}-${m}-${d}`;
}

export function getDefaultPlannerDates(now = new Date()): { dateFrom: string; dateTo: string } {
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const end = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 2);
  return {
    dateFrom: formatLocalDate(start),
    dateTo: formatLocalDate(end),
  };
}

export function isValidWorkHoursRange(start: string, end: string): boolean {
  const hhmm = /^([01]?\d|2[0-3]):([0-5]\d)$/;
  const m1 = hhmm.exec(start.trim());
  const m2 = hhmm.exec(end.trim());
  if (!m1 || !m2) return false;
  const mins1 = Number(m1[1]) * 60 + Number(m1[2]);
  const mins2 = Number(m2[1]) * 60 + Number(m2[2]);
  return mins2 > mins1;
}

export function buildPlannerIsoBounds(
  dateFrom: string,
  dateTo: string
): { dateFromIso: string; dateToIso: string } | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(dateFrom) || !/^\d{4}-\d{2}-\d{2}$/.test(dateTo)) {
    return null;
  }
  if (dateTo < dateFrom) return null;

  return {
    dateFromIso: `${dateFrom}T00:00:00Z`,
    dateToIso: `${dateTo}T23:59:59Z`,
  };
}

export function toggleStringSelection(list: readonly string[], item: string): string[] {
  return list.includes(item) ? list.filter((x) => x !== item) : [...list, item];
}

export function toggleIndexSelection(list: readonly number[], idx: number): number[] {
  return list.includes(idx) ? list.filter((x) => x !== idx) : [...list, idx];
}

export function formatBlockTimeRange(startIso: string, endIso: string): string {
  const start = new Date(startIso);
  const end = new Date(endIso);
  if (Number.isNaN(start.getTime()) || Number.isNaN(end.getTime())) {
    return `${startIso} – ${endIso}`;
  }
  const datePart = start.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  const startTime = start.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const endTime = end.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  return `${datePart}, ${startTime} – ${endTime}`;
}

export function getSearchResultHref(item: {
  itemType: string;
  id: string;
  documentCollectionId?: string | null;
}): string {
  switch (item.itemType) {
    case 'Task':
      return `/tasks?taskId=${encodeURIComponent(item.id)}`;
    case 'Note':
      return `/notes?noteId=${encodeURIComponent(item.id)}`;
    case 'DocumentChunk':
      return item.documentCollectionId
        ? `/documents?docId=${encodeURIComponent(item.documentCollectionId)}`
        : '/documents';
    default:
      return '/';
  }
}

export function getCitationHref(citation: {
  sourceType: string;
  sourceId: string;
  documentCollectionId?: string | null;
}): string {
  if (citation.sourceType === 'Note') {
    return `/notes?noteId=${encodeURIComponent(citation.sourceId)}`;
  }
  if (citation.sourceType === 'DocumentChunk') {
    return citation.documentCollectionId
      ? `/documents?docId=${encodeURIComponent(citation.documentCollectionId)}`
      : '/documents';
  }
  return '/documents';
}
