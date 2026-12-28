export interface AuthUser {
  isAdmin: boolean;
  isDisabled: boolean;
  hasPassword: boolean;
  googleLinked: boolean;
  emailConfirmed: boolean;
  id: string;
  accountId: number;
  phoneNumber: string | null;
  email: string;
  displayName: string;
  isAiAccessEnabled: boolean;
  createdAt: string;
}

export interface HealthStatus {
  status: string;
  timestamp: string;
  version: string;
  database: 'connected' | 'disconnected';
  aiServiceEnabled: boolean;
}

export interface AssistantQuotaDto {
  usageDateUtc: string;
  dailyRequestsUsed: number;
  dailyRequestsLimit: number;
  dailyTokensUsed: number;
  dailyTokensLimit: number;
  maxActiveJobsPerUser: number;
  activeJobsCount: number;
  aiServiceEnabled: boolean;
  isAiAccessEnabled: boolean;
}

export type ProcessingJobType =
  | 'DocumentIngest'
  | 'DocumentOcr'
  | 'KnowledgeExtract'
  | 'DocumentSummarize'
  | 'IndexEmbeddings';

export type JobStatus =
  | 'Created'
  | 'Queued'
  | 'Processing'
  | 'Completed'
  | 'Failed'
  | 'Cancelled';

export interface ProcessingJobSummary {
  id: string;
  workspaceId: string;
  documentCollectionId?: string | null;
  jobType: ProcessingJobType | string;
  actualModel?: string | null;
  status: JobStatus;
  totalItems: number;
  completedItems: number;
  promptTokens?: number;
  completionTokens?: number;
  totalTokens?: number;
  requestCount?: number;
  maxTotalTokens?: number;
  maxRequests?: number;
  remainingTotalTokens?: number;
  remainingRequests?: number;
  budgetRevision?: number;
  transientRetryCount?: number;
  repairCount?: number;
  processingDurationMs?: number | null;
  errorCode?: string | null;
  errorMessage?: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface ProcessingJobStatusDto {
  id: string;
  documentCollectionId?: string;
  jobType?: ProcessingJobType | string;
  status: JobStatus;
  totalItems: number;
  completedItems: number;
  promptTokens: number;
  completionTokens: number;
  totalTokens: number;
  requestCount: number;
  maxTotalTokens: number;
  maxRequests: number;
  remainingTotalTokens: number;
  remainingRequests: number;
  budgetRevision: number;
  transientRetryCount: number;
  repairCount: number;
  actualModel?: string | null;
  processingDurationMs?: number | null;
  errorCode?: string | null;
  errorMessage?: string | null;
  updatedAt: string;
}

export interface ProcessingJobDetail extends ProcessingJobSummary {}

export interface SourceFileDto {
  id: string;
  originalFileName: string;
  displayName: string;
  mimeType: string;
  format: string;
  sortOrder: number;
  originalOrder: number;
  contentHash: string;
  byteLength: number;
  charLength: number;
  extractionStatus: string;
  createdAt: string;
  updatedAt: string;
}

export interface ChunkSpanDto {
  sourceFileId: string;
  spanOrder: number;
  chunkStartOffset: number;
  chunkLength: number;
  fileStartOffset: number;
  fileLength: number;
}

export interface DocumentChunkDto {
  id: string;
  order: number;
  stableId: string;
  content: string;
  spans: ChunkSpanDto[];
}

export interface DocumentFilesResponse {
  documentCollectionId: string;
  sourceCount: number;
  isSourceLocked: boolean;
  isSourceMappingComplete: boolean;
  files: SourceFileDto[];
}

export interface DocumentCollectionSummary {
  id: string;
  workspaceId: string;
  projectId?: string | null;
  title: string;
  chunkCount: number;
  createdAt: string;
  updatedAt: string;
  sourceCount: number;
  isSourceLocked: boolean;
  isSourceMappingComplete: boolean;
  processingStatus: string;
}

export interface DocumentDetailResponse extends DocumentCollectionSummary {
  files: SourceFileDto[];
  chunks: DocumentChunkDto[];
}

export interface UploadResponse {
  documentCollectionId: string;
  workspaceId: string;
  projectId?: string | null;
  title: string;
  chunkCount: number;
  pendingOcrCount?: number;
  createdAt: string;
  sourceCount: number;
  processingStatus: string;
  files: SourceFileDto[];
}

export interface BatchUploadFileEntry {
  file: File;
  originalOrder: number;
  sortOrder: number;
  displayName?: string;
}

export interface KnowledgeEntityDto {
  id: string;
  workspaceId: string;
  documentCollectionId: string;
  canonicalName: string;
  category: string;
  aliases: string[];
  summary?: string | null;
  origin: string;
  status: string;
  conflictDetails?: string | null;
  isLocked: boolean;
  evidenceChunkId?: string | null;
  evidenceChunkStableId?: string | null;
  evidenceChunkOrder?: number | null;
  evidenceQuote?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface KnowledgeFactDto {
  id: string;
  workspaceId: string;
  documentCollectionId: string;
  factKey: string;
  factType: string;
  summary: string;
  suggestedDueDate?: string | null;
  convertedTaskItemId?: string | null;
  origin: string;
  status: string;
  conflictDetails?: string | null;
  isLocked: boolean;
  evidenceChunkId?: string | null;
  evidenceChunkStableId?: string | null;
  evidenceChunkOrder?: number | null;
  evidenceQuote?: string | null;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface ExtractKnowledgeResponse {
  documentCollectionId: string;
  extractedEntitiesCount: number;
  extractedFactsCount: number;
  totalTokens: number;
  modelUsed: string;
}

export interface UpsertKnowledgeEntityRequest {
  documentCollectionId?: string;
  canonicalName?: string;
  category?: string;
  aliases?: string[];
  summary?: string | null;
  status?: string;
  conflictDetails?: string | null;
  isLocked?: boolean;
  evidenceChunkId?: string | null;
  evidenceQuote?: string | null;
  expectedVersion?: number;
}

export interface UpsertKnowledgeFactRequest {
  documentCollectionId?: string;
  factKey?: string;
  factType?: string;
  summary?: string;
  suggestedDueDate?: string | null;
  status?: string;
  conflictDetails?: string | null;
  isLocked?: boolean;
  evidenceChunkId?: string | null;
  evidenceQuote?: string | null;
  expectedVersion?: number;
}

export type ProjectStatus = 'Active' | 'Archived';
export type TaskItemStatus = 'Todo' | 'InProgress' | 'Done' | 'Archived';
export type TaskPriority = 'Low' | 'Medium' | 'High' | 'Urgent';
export type WorkspaceRole = 'Owner' | 'Editor' | 'Viewer';

export interface WorkspaceDto {
  id: string;
  ownerId: string;
  name: string;
  isPersonal: boolean;
  createdAt: string;
  updatedAt: string;
  myRole?: WorkspaceRole;
  memberCount?: number;
}

export interface WorkspaceMemberDto {
  id: string;
  workspaceId: string;
  userId: string;
  email: string;
  displayName: string;
  role: WorkspaceRole;
  joinedAt: string;
}

export interface WorkspaceQuotaDto {
  workspaceId: string;
  usageDateUtc: string;
  dailyRequestsUsed: number;
  dailyRequestsLimit: number;
  dailyTokensUsed: number;
  dailyTokensLimit: number;
  aiServiceEnabled: boolean;
}

export interface ProjectDto {
  id: string;
  workspaceId: string;
  title: string;
  description?: string | null;
  color?: string | null;
  status: ProjectStatus;
  taskCount: number;
  noteCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface TaskChecklistItemDto {
  id: string;
  taskItemId: string;
  title: string;
  isDone: boolean;
  orderIndex: number;
}

export interface TaskItemDto {
  id: string;
  workspaceId: string;
  projectId?: string | null;
  projectTitle?: string | null;
  projectColor?: string | null;
  title: string;
  description?: string | null;
  status: TaskItemStatus;
  priority: TaskPriority;
  dueAt?: string | null;
  scheduledStartAt?: string | null;
  scheduledEndAt?: string | null;
  estimatedMinutes?: number | null;
  tags: string[];
  sourceNoteId?: string | null;
  sourceDocumentCollectionId?: string | null;
  sourceKnowledgeFactId?: string | null;
  orderIndex: number;
  checklistItems: TaskChecklistItemDto[];
  createdAt: string;
  updatedAt: string;
  assigneeUserId?: string | null;
  assigneeDisplayName?: string | null;
}

export interface NoteDto {
  id: string;
  workspaceId: string;
  projectId?: string | null;
  projectTitle?: string | null;
  title: string;
  content: string;
  tags: string[];
  isPinned: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface CalendarEventDto {
  parentEventId?: string | null;
  recurrenceSeriesId?: string | null;
  id: string;
  workspaceId: string;
  projectId?: string | null;
  projectTitle?: string | null;
  projectColor?: string | null;
  taskItemId?: string | null;
  title: string;
  description?: string | null;
  startAt: string;
  endAt: string;
  allDay: boolean;
  createdAt: string;
  updatedAt: string;
}

export type CalendarTaskSummaryDto = Pick<TaskItemDto,
  'id' | 'workspaceId' | 'projectId' | 'projectTitle' | 'projectColor' | 'title' | 'status' | 'priority' |
  'dueAt' | 'scheduledStartAt' | 'scheduledEndAt' | 'estimatedMinutes' | 'orderIndex' | 'createdAt' | 'updatedAt'>;

export interface AgendaResponseDto {
  workspaceId: string;
  from: string;
  to: string;
  events: CalendarEventDto[];
  tasks: CalendarTaskSummaryDto[];
}

export interface AiUsageSummaryDto {
  modelUsed: string;
  promptTokens: number;
  completionTokens: number;
  totalTokens: number;
  requestCount: number;
}

export interface SuggestedScheduleBlockDto {
  taskItemId: string;
  title: string;
  startAt: string;
  endAt: string;
  reason: string;
}

export interface PlanScheduleResponseDto {
  workspaceId: string;
  dateFrom: string;
  dateTo: string;
  suggestedBlocks: SuggestedScheduleBlockDto[];
  unscheduledTaskIds: string[];
  summary: string;
  usage: AiUsageSummaryDto;
}

export interface ApplyScheduleBlockInput {
  taskItemId: string;
  startAt: string;
  endAt: string;
  title?: string | null;
  createCalendarEvent?: boolean | null;
}

export interface ApplyScheduleResponseDto {
  appliedCount: number;
  updatedTasks: TaskItemDto[];
  createdEvents: CalendarEventDto[];
}

export interface BreakdownSubtaskDto {
  title: string;
  estimatedMinutes?: number | null;
}

export interface TaskBreakdownResponseDto {
  taskItemId: string;
  subtasks: BreakdownSubtaskDto[];
  usage: AiUsageSummaryDto;
}

export interface SuggestedActionItemDto {
  title: string;
  description?: string | null;
  priority: TaskPriority;
  suggestedDueDate?: string | null;
  estimatedMinutes?: number | null;
}

export interface NoteSummarizeResponseDto {
  noteId: string;
  summary: string;
  keyPoints: string[];
  suggestedActionItems: SuggestedActionItemDto[];
  usage: AiUsageSummaryDto;
}

export type SearchScope = 'all' | 'tasks' | 'notes' | 'documents';

export interface SearchResultItemDto {
  itemType: 'Task' | 'Note' | 'DocumentChunk' | string;
  id: string;
  workspaceId: string;
  documentCollectionId?: string | null;
  projectId?: string | null;
  title: string;
  snippet: string;
  sourceFileName?: string | null;
  chunkOrder?: number | null;
  score: number;
  updatedAt: string;
}

export interface SearchResponseDto {
  query: string;
  scope: string;
  workspaceId: string;
  usedSemanticSearch: boolean;
  results: SearchResultItemDto[];
}

export interface QaRequest {
  workspaceId?: string;
  question: string;
  projectId?: string | null;
  documentIds?: string[];
  includeNotes?: boolean;
}

export interface QaCitationDto {
  sourceType: 'DocumentChunk' | 'Note' | string;
  sourceId: string;
  documentCollectionId?: string | null;
  sourceFileName?: string | null;
  chunkOrder?: number | null;
  title?: string | null;
  quote: string;
}

export interface QaResponseDto {
  answer: string;
  grounded: boolean;
  citations: QaCitationDto[];
  usage: AiUsageSummaryDto;
}
