import type {
  AgendaResponseDto,
  CalendarEventDto,
  TaskItemDto,
  TaskItemStatus,
  TaskPriority,
} from '../api/types';

export interface GroupedTasks {
  Todo: TaskItemDto[];
  InProgress: TaskItemDto[];
  Done: TaskItemDto[];
  Archived: TaskItemDto[];
}

export function groupTasksByStatus(tasks: readonly TaskItemDto[]): GroupedTasks {
  const groups: GroupedTasks = {
    Todo: [],
    InProgress: [],
    Done: [],
    Archived: [],
  };

  for (const task of tasks) {
    if (task.status === 'Todo') groups.Todo.push(task);
    else if (task.status === 'InProgress') groups.InProgress.push(task);
    else if (task.status === 'Done') groups.Done.push(task);
    else if (task.status === 'Archived') groups.Archived.push(task);
  }

  for (const key of Object.keys(groups) as TaskItemStatus[]) {
    groups[key].sort((a, b) => a.orderIndex - b.orderIndex || a.createdAt.localeCompare(b.createdAt));
  }

  return groups;
}

export function nextOrderIndexForStatus(tasks: readonly TaskItemDto[], status: TaskItemStatus): number {
  let maxOrder = -1;
  for (const task of tasks) {
    if (task.status === status && task.orderIndex > maxOrder) {
      maxOrder = task.orderIndex;
    }
  }
  return maxOrder + 1;
}

export function parseTagInput(raw: string): string[] {
  if (!raw.trim()) return [];
  const result: string[] = [];
  const seen = new Set<string>();

  for (const segment of raw.split(',')) {
    const cleaned = segment.trim().replace(/\s+/g, ' ');
    if (!cleaned) continue;
    const truncated = cleaned.slice(0, 48);
    const key = truncated.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      result.push(truncated);
      if (result.length >= 20) break;
    }
  }

  return result;
}

export type MarkdownInlineToken =
  | { type: 'text'; text: string }
  | { type: 'bold'; text: string }
  | { type: 'italic'; text: string }
  | { type: 'code'; text: string }
  | { type: 'link'; text: string; href: string };

export type MarkdownBlock =
  | { type: 'heading'; level: 1 | 2 | 3; inlines: MarkdownInlineToken[] }
  | { type: 'paragraph'; inlines: MarkdownInlineToken[] }
  | { type: 'blockquote'; inlines: MarkdownInlineToken[] }
  | { type: 'list'; ordered: boolean; items: MarkdownInlineToken[][] }
  | { type: 'code'; text: string }
  | { type: 'hr' };

function isSafeLinkHref(rawUrl: string): boolean {
  const trimmed = rawUrl.trim();
  return (
    trimmed.startsWith('https://') ||
    trimmed.startsWith('http://') ||
    (trimmed.startsWith('/') && !/^\/[/\\]/.test(trimmed))
  );
}

function tokenizeInlineMarkdown(line: string): MarkdownInlineToken[] {
  const tokens: MarkdownInlineToken[] = [];
  const pattern = /(`[^`]+`|\*\*[^*]+\*\*|\*[^*]+\*|\[[^\]]+\]\([^)\s]+\))/g;
  let lastIndex = 0;
  let match: RegExpExecArray | null;

  while ((match = pattern.exec(line)) !== null) {
    if (match.index > lastIndex) {
      tokens.push({ type: 'text', text: line.slice(lastIndex, match.index) });
    }

    const token = match[0];
    if (token.startsWith('`') && token.endsWith('`')) {
      tokens.push({ type: 'code', text: token.slice(1, -1) });
    } else if (token.startsWith('**') && token.endsWith('**')) {
      tokens.push({ type: 'bold', text: token.slice(2, -2) });
    } else if (token.startsWith('*') && token.endsWith('*')) {
      tokens.push({ type: 'italic', text: token.slice(1, -1) });
    } else if (token.startsWith('[')) {
      const linkMatch = /^\[([^\]]+)\]\(([^)\s]+)\)$/.exec(token);
      if (linkMatch && isSafeLinkHref(linkMatch[2])) {
        tokens.push({ type: 'link', text: linkMatch[1], href: linkMatch[2].trim() });
      } else if (linkMatch) {
        tokens.push({ type: 'text', text: `${linkMatch[1]} (${linkMatch[2]})` });
      } else {
        tokens.push({ type: 'text', text: token });
      }
    }

    lastIndex = pattern.lastIndex;
  }

  if (lastIndex < line.length) {
    tokens.push({ type: 'text', text: line.slice(lastIndex) });
  }

  return tokens.length > 0 ? tokens : [{ type: 'text', text: '' }];
}

/**
 * Parses Markdown into structured AST blocks/inlines without generating raw HTML strings,
 * keeping note previews immune to XSS when rendered via standard Svelte text interpolation.
 */
export function parseMarkdownBlocks(markdown: string): MarkdownBlock[] {
  const normalized = (markdown ?? '').replace(/\r\n/g, '\n');
  if (!normalized.trim()) {
    return [];
  }

  const lines = normalized.split('\n');
  const blocks: MarkdownBlock[] = [];
  let inCodeFence = false;
  let codeLines: string[] = [];
  let pendingList: { ordered: boolean; items: MarkdownInlineToken[][] } | null = null;

  const flushList = () => {
    if (pendingList) {
      blocks.push({ type: 'list', ordered: pendingList.ordered, items: pendingList.items });
      pendingList = null;
    }
  };

  for (const rawLine of lines) {
    if (rawLine.trimStart().startsWith('```')) {
      flushList();
      if (!inCodeFence) {
        inCodeFence = true;
        codeLines = [];
      } else {
        blocks.push({ type: 'code', text: codeLines.join('\n') });
        inCodeFence = false;
        codeLines = [];
      }
      continue;
    }

    if (inCodeFence) {
      codeLines.push(rawLine);
      continue;
    }

    const trimmed = rawLine.trim();
    if (!trimmed) {
      flushList();
      continue;
    }

    if (trimmed === '---' || trimmed === '***') {
      flushList();
      blocks.push({ type: 'hr' });
      continue;
    }

    const headingMatch = /^(#{1,3})\s+(.*)$/.exec(trimmed);
    if (headingMatch) {
      flushList();
      blocks.push({
        type: 'heading',
        level: headingMatch[1].length as 1 | 2 | 3,
        inlines: tokenizeInlineMarkdown(headingMatch[2]),
      });
      continue;
    }

    if (trimmed.startsWith('> ')) {
      flushList();
      blocks.push({
        type: 'blockquote',
        inlines: tokenizeInlineMarkdown(trimmed.slice(2)),
      });
      continue;
    }

    const ulMatch = /^[-*]\s+(.*)$/.exec(trimmed);
    if (ulMatch) {
      if (!pendingList || pendingList.ordered) {
        flushList();
        pendingList = { ordered: false, items: [] };
      }
      pendingList.items.push(tokenizeInlineMarkdown(ulMatch[1]));
      continue;
    }

    const olMatch = /^\d+\.\s+(.*)$/.exec(trimmed);
    if (olMatch) {
      if (!pendingList || !pendingList.ordered) {
        flushList();
        pendingList = { ordered: true, items: [] };
      }
      pendingList.items.push(tokenizeInlineMarkdown(olMatch[1]));
      continue;
    }

    flushList();
    blocks.push({ type: 'paragraph', inlines: tokenizeInlineMarkdown(trimmed) });
  }

  if (inCodeFence) {
    blocks.push({ type: 'code', text: codeLines.join('\n') });
  }
  flushList();

  return blocks;
}

export function extractUniqueTags(items: ReadonlyArray<{ tags: readonly string[] }>): string[] {
  const seen = new Map<string, string>();
  for (const item of items) {
    for (const tag of item.tags) {
      const key = tag.toLowerCase();
      if (!seen.has(key)) seen.set(key, tag);
    }
  }
  return [...seen.values()].sort((a, b) => a.localeCompare(b));
}

export function shiftCalendarAnchor(
  anchor: Date,
  viewMode: 'month' | 'week',
  direction: -1 | 1
): Date {
  const next = new Date(anchor.getTime());
  if (viewMode === 'month') {
    const day = next.getDate();
    next.setDate(1);
    next.setMonth(next.getMonth() + direction);
    const lastDay = new Date(next.getFullYear(), next.getMonth() + 1, 0).getDate();
    next.setDate(Math.min(day, lastDay));
  } else {
    next.setDate(next.getDate() + direction * 7);
  }
  return next;
}

export function formatCalendarPeriodLabel(
  anchor: Date,
  viewMode: 'month' | 'week',
  cells: readonly CalendarCell[],
  locale?: string
): string {
  if (viewMode === 'month') {
    return anchor.toLocaleDateString(locale, { month: 'long', year: 'numeric' });
  }
  const first = cells[0]?.date;
  const last = cells[cells.length - 1]?.date;
  if (!first || !last) return '';
  return `${first.toLocaleDateString(locale)} – ${last.toLocaleDateString(locale)}`;
}

export function buildCalendarRangeBounds(cells: readonly CalendarCell[]): {
  fromIso: string;
  toIso: string;
} | null {
  if (cells.length === 0) return null;
  const rangeStart = new Date(cells[0].date.getTime());
  rangeStart.setHours(0, 0, 0, 0);
  const rangeEnd = new Date(cells[cells.length - 1].date.getTime());
  rangeEnd.setHours(23, 59, 59, 999);
  return { fromIso: rangeStart.toISOString(), toIso: rangeEnd.toISOString() };
}

export function toDateKey(date: Date): string {
  const y = date.getFullYear();
  const m = String(date.getMonth() + 1).padStart(2, '0');
  const d = String(date.getDate()).padStart(2, '0');
  return `${y}-${m}-${d}`;
}

export function toLocalDateTimeInput(isoString?: string | null): string {
  if (!isoString) return '';
  const dt = new Date(isoString);
  if (Number.isNaN(dt.getTime())) return '';
  const y = dt.getFullYear();
  const m = String(dt.getMonth() + 1).padStart(2, '0');
  const d = String(dt.getDate()).padStart(2, '0');
  const hh = String(dt.getHours()).padStart(2, '0');
  const mm = String(dt.getMinutes()).padStart(2, '0');
  return `${y}-${m}-${d}T${hh}:${mm}`;
}

export function fromLocalDateTimeInput(localValue: string): string | null {
  if (!localValue.trim()) return null;
  const dt = new Date(localValue);
  return Number.isNaN(dt.getTime()) ? null : dt.toISOString();
}

export interface TaskDraftFields {
  title: string;
  description: string;
  status: TaskItemStatus;
  priority: TaskPriority;
  projectId: string;
  dueLocal: string;
  scheduledStartLocal: string;
  scheduledEndLocal: string;
  estimatedMinutesInput: string;
  tagsInput: string;
  assigneeUserId: string;
}

export function createTaskDraft(source: TaskItemDto | null): TaskDraftFields {
  return {
    title: source?.title ?? '',
    description: source?.description ?? '',
    status: source?.status ?? 'Todo',
    priority: source?.priority ?? 'Medium',
    projectId: source?.projectId ?? '',
    dueLocal: source ? toLocalDateTimeInput(source.dueAt) : '',
    scheduledStartLocal: source ? toLocalDateTimeInput(source.scheduledStartAt) : '',
    scheduledEndLocal: source ? toLocalDateTimeInput(source.scheduledEndAt) : '',
    estimatedMinutesInput: source?.estimatedMinutes ? String(source.estimatedMinutes) : '',
    tagsInput: source ? source.tags.join(', ') : '',
    assigneeUserId: source?.assigneeUserId ?? '',
  };
}

export interface CalendarCell {
  dateKey: string;
  date: Date;
  inCurrentMonth: boolean;
}

export function buildCalendarWeekDays(anchorDate: Date): CalendarCell[] {
  const start = new Date(anchorDate.getFullYear(), anchorDate.getMonth(), anchorDate.getDate());
  const day = start.getDay(); // 0 = Sunday
  const mondayOffset = day === 0 ? -6 : 1 - day;
  start.setDate(start.getDate() + mondayOffset);

  const cells: CalendarCell[] = [];
  for (let i = 0; i < 7; i++) {
    const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i);
    cells.push({
      dateKey: toDateKey(d),
      date: d,
      inCurrentMonth: d.getMonth() === anchorDate.getMonth(),
    });
  }
  return cells;
}

export function buildCalendarMonthGrid(year: number, monthZeroBased: number): CalendarCell[] {
  const firstOfMonth = new Date(year, monthZeroBased, 1);
  const firstWeekday = firstOfMonth.getDay();
  const leadingDays = firstWeekday === 0 ? 6 : firstWeekday - 1;
  const gridStart = new Date(year, monthZeroBased, 1 - leadingDays);

  const cells: CalendarCell[] = [];
  for (let i = 0; i < 42; i++) {
    const d = new Date(gridStart.getFullYear(), gridStart.getMonth(), gridStart.getDate() + i);
    cells.push({
      dateKey: toDateKey(d),
      date: d,
      inCurrentMonth: d.getMonth() === monthZeroBased,
    });
  }
  return cells;
}

export interface DayAgendaBucket {
  events: CalendarEventDto[];
  tasks: AgendaResponseDto["tasks"];
}

export function partitionAgendaByDay(
  agenda: AgendaResponseDto | null,
  dateKeys: readonly string[]
): Record<string, DayAgendaBucket> {
  const buckets: Record<string, DayAgendaBucket> = {};
  for (const key of dateKeys) {
    buckets[key] = { events: [], tasks: [] };
  }
  if (!agenda) return buckets;

  // Sort once, then visit only visible dates overlapping each event.
  // Keep duplicate keys to preserve the previous bucketing behavior.
  const sortedKeys = [...dateKeys].sort();
  const lowerBound = (value: string): number => {
    let lo = 0;
    let hi = sortedKeys.length;
    while (lo < hi) {
      const mid = lo + Math.floor((hi - lo) / 2);
      if (sortedKeys[mid] < value) lo = mid + 1;
      else hi = mid;
    }
    return lo;
  };

  for (const ev of agenda.events) {
    const startKey = toDateKey(new Date(ev.startAt));
    const endKey = toDateKey(new Date(ev.endAt));
    for (let i = lowerBound(startKey); i < sortedKeys.length && sortedKeys[i] <= endKey; i++) {
      buckets[sortedKeys[i]].events.push(ev);
    }
  }

  for (const task of agenda.tasks) {
    const targetIso = task.scheduledStartAt ?? task.dueAt;
    if (!targetIso) continue;
    const key = toDateKey(new Date(targetIso));
    if (buckets[key]) {
      buckets[key].tasks.push(task);
    }
  }

  return buckets;
}
