export const MAX_FILES_PER_UPLOAD = 100;
export const MAX_SINGLE_FILE_BYTES = 10 * 1024 * 1024;
export const MAX_MULTI_TOTAL_BYTES = 25 * 1024 * 1024;
export const MAX_DISPLAY_NAME_LENGTH = 256;

export const SUPPORTED_UPLOAD_EXTENSIONS = [
  '.txt',
  '.md',
  '.pdf',
  '.docx',
  '.xlsx',
  '.png',
  '.jpg',
  '.jpeg',
  '.webp'
] as const;

export const SUPPORTED_UPLOAD_ACCEPT =
  '.txt,.md,.pdf,.docx,.xlsx,.png,.jpg,.jpeg,.webp,text/plain,text/markdown,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet,image/png,image/jpeg,image/webp';

export function getSupportedFileExtension(fileName: string): string | null {
  const lower = (fileName ?? '').trim().toLowerCase();
  for (const ext of SUPPORTED_UPLOAD_EXTENSIONS) {
    if (lower.endsWith(ext)) {
      return ext;
    }
  }
  return null;
}

export interface StagedUploadItem {
  uid: string;
  file: File;
  originalFileName: string;
  displayName: string;
  originalOrder: number;
  sortOrder: number;
}

export interface BatchRenamePreviewItem {
  uid: string;
  sortOrder: number;
  originalFileName: string;
  currentDisplayName: string;
  proposedDisplayName: string;
}

export interface StagedBudgetValidation {
  valid: boolean;
  totalBytes: number;
  errors: string[];
}

function isAsciiDigit(ch: string): boolean {
  const code = ch.charCodeAt(0);
  return code >= 48 && code <= 57;
}

function scanDigitsEnd(s: string, start: number): number {
  let i = start;
  while (i < s.length && isAsciiDigit(s[i])) i++;
  return i;
}

function scanNonDigitsEnd(s: string, start: number): number {
  let i = start;
  while (i < s.length && !isAsciiDigit(s[i])) i++;
  return i;
}

function trimLeadingZeros(token: string): string {
  let i = 0;
  while (i < token.length - 1 && token[i] === '0') i++;
  return token.slice(i);
}

function compareOrdinal(a: string, b: string): number {
  if (a === b) return 0;
  return a < b ? -1 : 1;
}

function compareDigitTokens(tokenA: string, tokenB: string): number {
  const sigA = trimLeadingZeros(tokenA);
  const sigB = trimLeadingZeros(tokenB);

  if (sigA.length !== sigB.length) {
    return sigA.length - sigB.length;
  }

  const sigCmp = compareOrdinal(sigA, sigB);
  if (sigCmp !== 0) return sigCmp;

  if (tokenA.length !== tokenB.length) {
    return tokenA.length - tokenB.length;
  }

  return 0;
}

function foldScalarOrdinalIgnoreCase(scalar: string, cp: number): string {
  if (cp >= 97 && cp <= 122) {
    return String.fromCharCode(cp - 32);
  }
  if (cp < 128) return scalar;

  // .NET OrdinalIgnoreCase folds lowercase Greek ypogegrammeni letters to single titlecase scalars
  if (
    (cp >= 0x1f80 && cp <= 0x1f87) ||
    (cp >= 0x1f90 && cp <= 0x1f97) ||
    (cp >= 0x1fa0 && cp <= 0x1fa7)
  ) {
    return String.fromCodePoint(cp + 8);
  }
  if (cp === 0x1fb3) return '\u1FBC';
  if (cp === 0x1fc3) return '\u1FCC';
  if (cp === 0x1ff3) return '\u1FFC';

  // Preserve .NET OrdinalIgnoreCase non-folding scalars where JS toUpperCase expands or adds newer Unicode folds
  if (
    cp === 0x0130 ||
    cp === 0x0131 ||
    cp === 0x017f ||
    cp === 0x019b ||
    cp === 0x0264 ||
    cp === 0x1c8a ||
    cp === 0xa7cd ||
    cp === 0xa7cf ||
    cp === 0xa7d3 ||
    cp === 0xa7d5 ||
    cp === 0xa7db ||
    (cp >= 0x16ebb && cp <= 0x16ed3)
  ) {
    return scalar;
  }

  const upper = scalar.toUpperCase();
  const firstCp = upper.codePointAt(0);
  if (firstCp !== undefined) {
    const firstLen = firstCp > 0xffff ? 2 : 1;
    if (upper.length === firstLen) {
      return upper;
    }
  }
  return scalar;
}

function foldSpanOrdinalIgnoreCase(span: string): string {
  let result = '';
  for (let i = 0; i < span.length; ) {
    const cp = span.codePointAt(i)!;
    const step = cp > 0xffff ? 2 : 1;
    const scalar = span.slice(i, i + step);
    result += foldScalarOrdinalIgnoreCase(scalar, cp);
    i += step;
  }
  return result;
}

/**
 * Mirrors C# NaturalSortComparer cleanly: NFKC normalization, overflow-safe arbitrary-length
 * digit runs, Unicode-scalar .NET OrdinalIgnoreCase fallback to ordinal, so chapter1 < chapter2 < chapter10.
 */
export function compareNaturalNames(x: string, y: string): number {
  const a = (x ?? '').normalize('NFKC');
  const b = (y ?? '').normalize('NFKC');
  if (a === b) return 0;

  let ia = 0;
  let ib = 0;

  while (ia < a.length && ib < b.length) {
    const aDigit = isAsciiDigit(a[ia]);
    const bDigit = isAsciiDigit(b[ib]);

    if (aDigit && bDigit) {
      const nextA = scanDigitsEnd(a, ia);
      const nextB = scanDigitsEnd(b, ib);
      const cmp = compareDigitTokens(a.slice(ia, nextA), b.slice(ib, nextB));
      if (cmp !== 0) return cmp;
      ia = nextA;
      ib = nextB;
    } else if (aDigit !== bDigit) {
      return aDigit ? -1 : 1;
    } else {
      const nextA = scanNonDigitsEnd(a, ia);
      const nextB = scanNonDigitsEnd(b, ib);
      const spanA = a.slice(ia, nextA);
      const spanB = b.slice(ib, nextB);

      const ignoreCaseCmp = compareOrdinal(
        foldSpanOrdinalIgnoreCase(spanA),
        foldSpanOrdinalIgnoreCase(spanB)
      );
      if (ignoreCaseCmp !== 0) return ignoreCaseCmp;

      ia = nextA;
      ib = nextB;
    }
  }

  if (ia < a.length || ib < b.length) {
    return ia < a.length ? 1 : -1;
  }

  // Case-only tie-breaker only after all numeric/text tokens match case-insensitively
  return compareOrdinal(a, b);
}

function reindexSortOrder(items: StagedUploadItem[]): StagedUploadItem[] {
  return items.map((item, idx) => ({ ...item, sortOrder: idx }));
}

export function normalizeStagedOrders(items: StagedUploadItem[]): StagedUploadItem[] {
  const origSorted = [...items].sort((a, b) => a.originalOrder - b.originalOrder);
  const origRankByUid = new Map<string, number>();
  origSorted.forEach((item, idx) => origRankByUid.set(item.uid, idx));

  return items.map((item, idx) => ({
    ...item,
    originalOrder: origRankByUid.get(item.uid) ?? idx,
    sortOrder: idx
  }));
}

export function removeStagedItemByUid(
  items: StagedUploadItem[],
  uid: string
): StagedUploadItem[] {
  return normalizeStagedOrders(items.filter((item) => item.uid !== uid));
}

type NaturalNameToken = { value: string; folded: string; digit: boolean };

function prepareNaturalNameTokens(normalized: string): NaturalNameToken[] {
  const tokens: NaturalNameToken[] = [];
  for (let start = 0; start < normalized.length;) {
    const digit = isAsciiDigit(normalized[start]);
    const end = digit ? scanDigitsEnd(normalized, start) : scanNonDigitsEnd(normalized, start);
    const value = normalized.slice(start, end);
    tokens.push({ value, folded: digit ? '' : foldSpanOrdinalIgnoreCase(value), digit });
    start = end;
  }
  return tokens;
}

export function sortStagedByNaturalOrder(
  items: StagedUploadItem[],
  descending = false
): StagedUploadItem[] {
  if (items.length < 2) return reindexSortOrder(items);
  // Prepare each name once, instead of repeating Unicode work in every comparison.
  const prepared = items.map(item => ({ item, normalized: (item.displayName ?? '').normalize('NFKC'), tokens: null as NaturalNameToken[] | null }));
  prepared.sort((a, b) => {
    let cmp = 0;
    if (a.normalized !== b.normalized) {
      a.tokens ??= prepareNaturalNameTokens(a.normalized);
      b.tokens ??= prepareNaturalNameTokens(b.normalized);
      const count = Math.min(a.tokens.length, b.tokens.length);
      for (let i = 0; i < count; i++) {
        const x = a.tokens[i];
        const y = b.tokens[i];
        cmp = x.digit && y.digit ? compareDigitTokens(x.value, y.value)
          : x.digit !== y.digit ? (x.digit ? -1 : 1) : compareOrdinal(x.folded, y.folded);
        if (cmp !== 0) break;
      }
      if (cmp === 0) cmp = a.tokens.length - b.tokens.length;
      if (cmp === 0) cmp = compareOrdinal(a.normalized, b.normalized);
    }
    if (cmp !== 0) return descending ? -cmp : cmp;
    return a.item.originalOrder - b.item.originalOrder;
  });
  return reindexSortOrder(prepared.map(entry => entry.item));
}

export function restoreStagedOriginalOrder(items: StagedUploadItem[]): StagedUploadItem[] {
  const sorted = [...items].sort((a, b) => a.originalOrder - b.originalOrder);
  return reindexSortOrder(sorted);
}

export function moveStagedItem(
  items: StagedUploadItem[],
  fromIndex: number,
  toIndex: number
): StagedUploadItem[] {
  if (
    fromIndex < 0 ||
    fromIndex >= items.length ||
    toIndex < 0 ||
    toIndex >= items.length ||
    fromIndex === toIndex
  ) {
    return items;
  }

  const next = [...items];
  const [moved] = next.splice(fromIndex, 1);
  next.splice(toIndex, 0, moved);
  return reindexSortOrder(next);
}

function hasControlOrSeparatorOrUnpairedSurrogate(text: string): boolean {
  if (text.includes('/') || text.includes('\\')) return true;
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code === 0 || code < 32 || (code >= 0x7f && code <= 0x9f)) {
      return true;
    }
    if (code >= 0xd800 && code <= 0xdbff) {
      const nextCode = i + 1 < text.length ? text.charCodeAt(i + 1) : 0;
      if (nextCode < 0xdc00 || nextCode > 0xdfff) return true;
      i++;
    } else if (code >= 0xdc00 && code <= 0xdfff) {
      return true;
    }
  }
  return false;
}

export function validateDisplayNameClient(raw: string): {
  valid: boolean;
  normalized: string;
  error?: string;
} {
  const trimmed = (raw ?? '').trim();
  if (!trimmed) {
    return { valid: false, normalized: '', error: 'Display name cannot be empty.' };
  }
  if (hasControlOrSeparatorOrUnpairedSurrogate(trimmed)) {
    return {
      valid: false,
      normalized: '',
      error: 'Display name contains invalid path separators, control characters, or unpaired surrogates.'
    };
  }
  const normalized = trimmed.normalize('NFKC').trim();
  if (!normalized) {
    return { valid: false, normalized: '', error: 'Display name cannot be empty after normalization.' };
  }
  if (hasControlOrSeparatorOrUnpairedSurrogate(normalized)) {
    return {
      valid: false,
      normalized: '',
      error: 'Display name contains invalid path separators, control characters, or unpaired surrogates after normalization.'
    };
  }
  if (normalized.length > MAX_DISPLAY_NAME_LENGTH) {
    return {
      valid: false,
      normalized: '',
      error: `Display name cannot exceed ${MAX_DISPLAY_NAME_LENGTH} characters.`
    };
  }
  return { valid: true, normalized };
}

export function buildBatchRenamePreview(
  items: StagedUploadItem[],
  prefix: string,
  startNumber: number
): { items: BatchRenamePreviewItem[]; error?: string } {
  if (items.length === 0) return { items: [] };
  const cleanStart = Number.isFinite(startNumber) && startNumber >= 0 ? Math.floor(startNumber) : 1;
  const maxNum = cleanStart + items.length - 1;
  const padWidth = Math.max(3, String(maxNum).length);
  const cleanPrefix = prefix ?? '';

  const preview: BatchRenamePreviewItem[] = [];
  for (let i = 0; i < items.length; i++) {
    const numStr = String(cleanStart + i).padStart(padWidth, '0');
    const origExt = getSupportedFileExtension(items[i].originalFileName) ?? '.txt';
    const candidate = `${cleanPrefix}${numStr}${origExt}`;
    const check = validateDisplayNameClient(candidate);
    if (!check.valid) {
      return { items: [], error: check.error };
    }
    preview.push({
      uid: items[i].uid,
      sortOrder: items[i].sortOrder,
      originalFileName: items[i].originalFileName,
      currentDisplayName: items[i].displayName,
      proposedDisplayName: check.normalized
    });
  }

  return { items: preview };
}

export function validateStagedFilesBudget(items: StagedUploadItem[]): StagedBudgetValidation {
  const errors: string[] = [];
  let totalBytes = 0;

  if (items.length > MAX_FILES_PER_UPLOAD) {
    errors.push(`Too many files: ${items.length} selected (max ${MAX_FILES_PER_UPLOAD}).`);
  }

  for (const item of items) {
    totalBytes += item.file.size;
    if (!getSupportedFileExtension(item.originalFileName)) {
      errors.push(
        `"${item.originalFileName}" is not a supported document format (.txt, .md, .pdf, .docx, .xlsx, .png, .jpg, .webp).`
      );
    }
    if (item.file.size === 0) {
      errors.push(`"${item.originalFileName}" is empty (0 bytes).`);
    } else if (item.file.size > MAX_SINGLE_FILE_BYTES) {
      errors.push(`"${item.originalFileName}" exceeds the 10 MB per-file limit.`);
    }

    const nameCheck = validateDisplayNameClient(item.displayName);
    if (!nameCheck.valid) {
      errors.push(`"${item.originalFileName}": ${nameCheck.error}`);
    }
  }

  if (items.length > 1 && totalBytes > MAX_MULTI_TOTAL_BYTES) {
    errors.push(
      `Total multi-file upload size ${(totalBytes / (1024 * 1024)).toFixed(2)} MB exceeds the 25 MB limit.`
    );
  }

  return {
    valid: items.length > 0 && errors.length === 0,
    totalBytes,
    errors
  };
}

export function formatByteSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}
