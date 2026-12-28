import { t } from '#lib/i18n.svelte.js';
import { API_BASE, ApiHttpError, apiFetch, fetchWithAntiforgery, readApiErrorInfo } from './http';
import type {
  BatchUploadFileEntry,
  DocumentCollectionSummary,
  DocumentDetailResponse,
  DocumentFilesResponse,
  SourceFileDto,
  UploadResponse
} from './types';

export async function uploadDocument(
  file: File,
  title: string,
  languageHint?: string,
  workspaceId?: string
): Promise<UploadResponse> {
  const form = new FormData();
  form.append('title', title);
  if (languageHint?.trim()) {
    form.append('languageHint', languageHint.trim());
  }
  if (workspaceId?.trim()) {
    form.append('workspaceId', workspaceId.trim());
  }
  form.append('file', file);

  const res = await fetchWithAntiforgery('/documents/upload', 'POST', {
    body: form
  });

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Upload failed (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as UploadResponse;
}

export async function uploadDocumentBatch(
  items: BatchUploadFileEntry[],
  title: string,
  languageHint?: string,
  workspaceId?: string
): Promise<UploadResponse> {
  const form = new FormData();
  form.append('title', title);
  if (languageHint?.trim()) {
    form.append('languageHint', languageHint.trim());
  }
  if (workspaceId?.trim()) {
    form.append('workspaceId', workspaceId.trim());
  }

  const manifest = items.map((item, idx) => ({
    fileIndex: idx,
    originalOrder: item.originalOrder,
    sortOrder: item.sortOrder,
    displayName: item.displayName
  }));
  form.append('fileManifestJson', JSON.stringify(manifest));

  for (const item of items) {
    form.append('files', item.file, item.file.name);
  }

  const res = await fetchWithAntiforgery('/documents/upload', 'POST', {
    body: form
  });

  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Upload failed (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }

  return (await res.json()) as UploadResponse;
}

export function listDocuments(workspaceId?: string): Promise<DocumentCollectionSummary[]> {
  const qs = workspaceId ? `?workspaceId=${encodeURIComponent(workspaceId)}` : '';
  return apiFetch<DocumentCollectionSummary[]>(`/documents${qs}`);
}

export function getDocumentDetail(id: string): Promise<DocumentDetailResponse> {
  return apiFetch<DocumentDetailResponse>(`/documents/${encodeURIComponent(id)}`);
}

export async function deleteDocument(id: string): Promise<void> {
  const res = await fetchWithAntiforgery(`/documents/${encodeURIComponent(id)}`, 'DELETE');
  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to delete document (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }
}

export async function getDocumentFiles(documentCollectionId: string): Promise<SourceFileDto[]> {
  const res = await apiFetch<DocumentFilesResponse>(
    `/documents/${encodeURIComponent(documentCollectionId)}/files`
  );
  return res.files ?? [];
}

export async function renameDocumentFile(
  documentCollectionId: string,
  fileId: string,
  displayName: string
): Promise<SourceFileDto> {
  const res = await fetchWithAntiforgery(
    `/documents/${encodeURIComponent(documentCollectionId)}/files/${encodeURIComponent(fileId)}/name`,
    'PATCH',
    {
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ displayName })
    }
  );
  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to rename file (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }
  return (await res.json()) as SourceFileDto;
}

export async function batchRenameDocumentFiles(
  documentCollectionId: string,
  items: { fileId: string; displayName: string }[]
): Promise<SourceFileDto[]> {
  const res = await fetchWithAntiforgery(
    `/documents/${encodeURIComponent(documentCollectionId)}/files/names`,
    'PATCH',
    {
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ items })
    }
  );
  if (!res.ok) {
    const err = await readApiErrorInfo(res, `Failed to batch rename files (${res.status})`);
    throw new ApiHttpError(err.message, res.status, err.code);
  }
  const payload = (await res.json()) as { files?: SourceFileDto[] };
  return payload.files ?? [];
}

export function getSourceFileDownloadUrl(documentCollectionId: string, fileId: string): string {
  return `${API_BASE}/documents/${encodeURIComponent(documentCollectionId)}/files/${encodeURIComponent(fileId)}/download`;
}
