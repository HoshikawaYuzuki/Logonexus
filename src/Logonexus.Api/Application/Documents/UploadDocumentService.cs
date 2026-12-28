using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Data;
using Logonexus.Api.Endpoints;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Logonexus.Api.Application.Documents;

internal sealed record UploadDocumentFileInput(string FileName, byte[] Bytes);

internal sealed record UploadDocumentCommand(
    string Title,
    string? LanguageHint,
    bool IsSingleFileMode,
    IReadOnlyList<UploadDocumentFileInput> Files,
    IReadOnlyList<UploadFileManifestEntry>? ManifestEntries,
    Guid? WorkspaceId = null,
    Guid? ProjectId = null);

/// <summary>
/// Application service handling atomic single/multi-file document decoding, persistence, and disconnect safety.
/// </summary>
internal sealed class UploadDocumentService(
    LogonexusDbContext db,
    TxtParser parser,
    DocumentParserRegistry parserRegistry,
    IFileStorageService fileStorage,
    IServiceScopeFactory scopeFactory,
    WorkspaceResourceResolver resolver,
    IUploadTransactionHook transactionHook,
    ILoggerFactory loggerFactory)
{
    public async Task<UseCaseResult<object>> UploadAsync(
        Guid ownerId,
        UploadDocumentCommand cmd,
        string traceId,
        Func<bool> isClientAborted,
        CancellationToken ct)
    {
        var uploadLogger = loggerFactory.CreateLogger("DocumentUpload");
        var documentCollectionId = Guid.NewGuid();
        var uploadedFileCount = cmd.Files.Count;
        var uploadedTotalBytes = cmd.Files.Sum(f => (long)f.Bytes.Length);
        IDbContextTransaction? tx = null;
        var stage = "decode_assemble";
        var commitAttempted = false;
        var committed = false;
        var savedStorageKeys = new List<string>();

        try
        {
            var allPlainTextOnly = cmd.Files.All(f =>
            {
                return DocumentFileFormats.TryResolve(f.FileName, out var desc) && !desc.IsBinary;
            });

            string combinedRawContent;
            IReadOnlyList<SourceFile> sourceFiles;
            IReadOnlyList<DocumentChunk> chunks;
            IReadOnlyList<SegmentSourceSpan> sourceSpans;
            string sourceManifestHash;
            var pendingOcrCount = 0;
            var pendingBinaryWrites = new List<(string StorageKey, byte[] Bytes)>();

            if (allPlainTextOnly && cmd.IsSingleFileMode)
            {
                var single = cmd.Files[0];
                var assembly = MultiFileDocumentAssembler.AssembleSingleFile(
                    single.Bytes,
                    documentCollectionId,
                    ownerId,
                    single.FileName,
                    cmd.LanguageHint,
                    parser);

                combinedRawContent = assembly.CombinedRawContent;
                sourceFiles = assembly.SourceFiles;
                chunks = assembly.Chunks;
                sourceSpans = assembly.SourceSpans;
                sourceManifestHash = assembly.SourceManifestHash;
            }
            else if (allPlainTextOnly)
            {
                var uploadItems = new List<MultiFileUploadItem>(cmd.ManifestEntries!.Count);
                foreach (var entry in cmd.ManifestEntries)
                {
                    var file = cmd.Files[entry.FileIndex];
                    var origName = MultiFileDocumentAssembler.SanitizeOriginalFileName(file.FileName);
                    var dispName = entry.DisplayName is not null
                        ? MultiFileDocumentAssembler.ValidateDisplayName(entry.DisplayName)
                        : origName;

                    uploadItems.Add(new MultiFileUploadItem(
                        Bytes: file.Bytes,
                        OriginalFileName: origName,
                        DisplayName: dispName,
                        SortOrder: entry.SortOrder,
                        OriginalOrder: entry.OriginalOrder));
                }

                var assembly = MultiFileDocumentAssembler.AssembleMultiFile(
                    uploadItems,
                    documentCollectionId,
                    ownerId,
                    cmd.LanguageHint);

                combinedRawContent = assembly.CombinedRawContent;
                sourceFiles = assembly.SourceFiles;
                chunks = assembly.Chunks;
                sourceSpans = assembly.SourceSpans;
                sourceManifestHash = assembly.SourceManifestHash;
            }
            else
            {
                var entries = cmd.IsSingleFileMode
                    ? [new UploadFileManifestEntry(FileIndex: 0, OriginalOrder: 0, SortOrder: 0, DisplayName: null)]
                    : cmd.ManifestEntries!;

                var parsedInputs = new List<ParsedSourceFileInput>(entries.Count);
                foreach (var entry in entries)
                {
                    var file = cmd.Files[entry.FileIndex];
                    var origName = MultiFileDocumentAssembler.SanitizeOriginalFileName(file.FileName);
                    var dispName = entry.DisplayName is not null
                        ? MultiFileDocumentAssembler.ValidateDisplayName(entry.DisplayName)
                        : origName;

                    var (descriptor, parsed) = await parserRegistry.ParseAsync(file.Bytes, origName, cmd.LanguageHint, ct);
                    string? storageKey = null;
                    if (descriptor.IsBinary)
                    {
                        var sourceFileId = Guid.NewGuid();
                        storageKey = DocumentFileFormats.BuildStorageKey(ownerId, documentCollectionId, sourceFileId, origName);
                        pendingBinaryWrites.Add((storageKey, file.Bytes));
                        parsedInputs.Add(new ParsedSourceFileInput(
                            Bytes: file.Bytes,
                            OriginalFileName: origName,
                            DisplayName: dispName,
                            SortOrder: entry.SortOrder,
                            OriginalOrder: entry.OriginalOrder,
                            Format: descriptor.Format,
                            MimeType: descriptor.MimeType,
                            NormalizedContent: parsed.NormalizedContent,
                            RequiresOcr: parsed.RequiresOcr,
                            StorageKey: storageKey,
                            SourceFileId: sourceFileId));
                    }
                    else
                    {
                        parsedInputs.Add(new ParsedSourceFileInput(
                            Bytes: file.Bytes,
                            OriginalFileName: origName,
                            DisplayName: dispName,
                            SortOrder: entry.SortOrder,
                            OriginalOrder: entry.OriginalOrder,
                            Format: descriptor.Format,
                            MimeType: descriptor.MimeType,
                            NormalizedContent: parsed.NormalizedContent,
                            RequiresOcr: parsed.RequiresOcr,
                            StorageKey: null));
                    }
                }

                var assembled = MultiFileDocumentAssembler.AssembleParsedCollection(
                    parsedInputs,
                    documentCollectionId,
                    ownerId);

                combinedRawContent = assembled.CombinedRawContent;
                sourceFiles = assembled.SourceFiles;
                chunks = assembled.Chunks;
                sourceSpans = assembled.SourceSpans;
                sourceManifestHash = assembled.SourceManifestHash;
                pendingOcrCount = assembled.PendingOcrCount;
            }

            ct.ThrowIfCancellationRequested();

            var wsResult = await resolver.ResolveWorkspaceAccessAsync(
                ownerId,
                cmd.WorkspaceId.HasValue && cmd.WorkspaceId.Value != Guid.Empty ? cmd.WorkspaceId : null,
                ownerDisplayName: null,
                requireWrite: true,
                ct);
            if (!wsResult.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(wsResult);
            }
            var workspaceId = wsResult.Value.WorkspaceId;

            if (cmd.ProjectId.HasValue && cmd.ProjectId.Value != Guid.Empty)
            {
                var projectExists = await db.Projects
                    .AsNoTracking()
                    .AnyAsync(p => p.Id == cmd.ProjectId.Value && p.WorkspaceId == workspaceId, ct);
                if (!projectExists)
                {
                    return UseCaseResult<object>.NotFound("Project not found.");
                }
            }

            stage = "binary_storage_write";
            foreach (var (storageKey, binBytes) in pendingBinaryWrites)
            {
                ct.ThrowIfCancellationRequested();
                savedStorageKeys.Add(storageKey);
                await using var binStream = new MemoryStream(binBytes, writable: false);
                await fileStorage.SaveAsync(storageKey, binStream, ct);
            }

            var uploadedAt = sourceFiles.Count > 0 ? sourceFiles[0].CreatedAt : DateTime.UtcNow;
            var initialStatus = pendingOcrCount > 0
                ? DocumentProcessingStatus.Processing
                : DocumentProcessingStatus.Ready;

            var doc = new DocumentCollection
            {
                Id = documentCollectionId,
                WorkspaceId = workspaceId,
                OwnerId = ownerId,
                ProjectId = cmd.ProjectId,
                Title = cmd.Title,
                CombinedRawContent = combinedRawContent,
                SourceCount = sourceFiles.Count,
                SourceManifestHash = sourceManifestHash,
                IsSourceLocked = true,
                IsSourceMappingComplete = true,
                ProcessingStatus = initialStatus,
                CreatedAt = uploadedAt,
                UpdatedAt = uploadedAt
            };

            db.DocumentCollections.Add(doc);
            db.SourceFiles.AddRange(sourceFiles);
            db.DocumentChunks.AddRange(chunks);
            db.SegmentSourceSpans.AddRange(sourceSpans);

            await DatabaseTransactionHelper.PersistStagedUploadAsync(
                db,
                documentCollectionId,
                transactionHook,
                activeTx => tx = activeTx,
                () => stage = "db_save",
                () =>
                {
                    stage = "db_commit";
                    commitAttempted = true;
                },
                ct);

            committed = true;

            await transactionHook.OnAfterCommitBeforeResponseAsync(documentCollectionId, ct);

            uploadLogger.LogInformation(
                "Document collection persisted cleanly (documentCollectionId={DocumentCollectionId}, userId={UserId}, files={FileCount}, bytes={TotalBytes}, chunks={ChunkCount}, pendingOcr={PendingOcrCount}, traceId={TraceId}).",
                doc.Id, ownerId, uploadedFileCount, uploadedTotalBytes, chunks.Count, pendingOcrCount, traceId);

            return UseCaseResult<object>.Ok(new
            {
                documentCollectionId = doc.Id,
                workspaceId = doc.WorkspaceId,
                projectId = doc.ProjectId,
                title = doc.Title,
                chunkCount = chunks.Count,
                pendingOcrCount,
                createdAt = doc.CreatedAt,
                sourceCount = doc.SourceCount,
                processingStatus = doc.ProcessingStatus.ToString(),
                files = sourceFiles
                    .OrderBy(f => f.SortOrder)
                    .Select(EndpointBoundaryHelpers.ToSourceFileDto)
                    .ToList()
            });
        }
        catch (OperationCanceledException) when (isClientAborted() || ct.IsCancellationRequested)
        {
            if (committed)
            {
                uploadLogger.LogInformation(
                    "Client disconnected after commit completed; committed document data preserved (phase=post_commit, outcome=committed_preserved_on_disconnect, documentCollectionId={DocumentCollectionId}, userId={UserId}, files={FileCount}, bytes={TotalBytes}, traceId={TraceId}).",
                    documentCollectionId, ownerId, uploadedFileCount, uploadedTotalBytes, traceId);
                return UseCaseResult<object>.Aborted(suppressStatusWrite: true);
            }

            if (!commitAttempted)
            {
                await RollbackAndClearAsync(tx, savedStorageKeys);
                uploadLogger.LogInformation(
                    "Client disconnected before commit; rolled back staged upload cleanly (phase=pre_commit, outcome=rolled_back_on_disconnect, documentCollectionId={DocumentCollectionId}, userId={UserId}, files={FileCount}, bytes={TotalBytes}, traceId={TraceId}).",
                    documentCollectionId, ownerId, uploadedFileCount, uploadedTotalBytes, traceId);
                return UseCaseResult<object>.Aborted();
            }

            await RollbackAndClearAsync(tx, storageKeysToDelete: null);

            try
            {
                await using var verifyScope = scopeFactory.CreateAsyncScope();
                var verifyDb = verifyScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
                var exists = await verifyDb.DocumentCollections.AsNoTracking().AnyAsync(d => d.Id == documentCollectionId, CancellationToken.None);
                if (!exists)
                {
                    await DeleteSavedStorageKeysAsync(savedStorageKeys);
                }
                uploadLogger.LogWarning(
                    "Client disconnected during CommitAsync (phase=during_commit, outcome={Outcome}, documentCollectionId={DocumentCollectionId}, userId={UserId}, traceId={TraceId}).",
                    exists ? "committed_verified" : "rolled_back", documentCollectionId, ownerId, traceId);
                return UseCaseResult<object>.Aborted(suppressStatusWrite: exists);
            }
            catch (Exception verifyEx)
            {
                var verifyInfo = SafeExceptionLogInfo.Inspect(verifyEx);
                uploadLogger.LogError(
                    "Client disconnected during CommitAsync and reachability verification failed (phase=during_commit, outcome=indeterminate, exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}, documentCollectionId={DocumentCollectionId}, userId={UserId}, traceId={TraceId}).",
                    verifyInfo.ExceptionType, verifyInfo.InnerExceptionType, verifyInfo.SqlState, documentCollectionId, ownerId, traceId);
                return UseCaseResult<object>.ServerError("An unexpected server error occurred.", traceId);
            }
        }
        catch (ArgumentException ex) when (!commitAttempted)
        {
            await RollbackAndClearAsync(tx, savedStorageKeys);
            return UseCaseResult<object>.BadRequestRawText(ex.Message);
        }
        catch (InvalidOperationException ex) when (!commitAttempted)
        {
            await RollbackAndClearAsync(tx, savedStorageKeys);
            return UseCaseResult<object>.BadRequestRawText(ex.Message);
        }
        catch (Exception ex) when (commitAttempted && !committed)
        {
            await RollbackAndClearAsync(tx, storageKeysToDelete: null);

            var commitExInfo = SafeExceptionLogInfo.Inspect(ex);
            try
            {
                await using var verifyScope = scopeFactory.CreateAsyncScope();
                var verifyDb = verifyScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
                var exists = await verifyDb.DocumentCollections.AsNoTracking().AnyAsync(d => d.Id == documentCollectionId, CancellationToken.None);
                if (!exists)
                {
                    await DeleteSavedStorageKeysAsync(savedStorageKeys);
                }
                uploadLogger.LogWarning(
                    "Upload CommitAsync fault verified via fresh DB query (phase=during_commit, outcome={Outcome}, exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}, documentCollectionId={DocumentCollectionId}, userId={UserId}, traceId={TraceId}).",
                    exists ? "committed_verified" : "rolled_back", commitExInfo.ExceptionType, commitExInfo.InnerExceptionType, commitExInfo.SqlState, documentCollectionId, ownerId, traceId);
            }
            catch (Exception verifyEx)
            {
                var verifyInfo = SafeExceptionLogInfo.Inspect(verifyEx);
                uploadLogger.LogError(
                    "Upload CommitAsync fault verification failed (phase=during_commit, outcome=indeterminate, exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}, documentCollectionId={DocumentCollectionId}, userId={UserId}, traceId={TraceId}).",
                    verifyInfo.ExceptionType, verifyInfo.InnerExceptionType, verifyInfo.SqlState, documentCollectionId, ownerId, traceId);
            }

            return UseCaseResult<object>.ServerError("An unexpected server error occurred.", traceId);
        }
        catch (IOException ioEx) when (!commitAttempted && !committed)
        {
            await RollbackAndClearAsync(tx, savedStorageKeys);
            uploadLogger.LogError(
                "Document upload stream I/O failure (stage={Stage}, fileCount={FileCount}, totalBytes={TotalBytes}, exceptionType={ExceptionType}, traceId={TraceId}).",
                stage, uploadedFileCount, uploadedTotalBytes, ioEx.GetType().Name, traceId);
            return UseCaseResult<object>.ServerError("An unexpected server error occurred.", traceId);
        }
        catch (DbUpdateException dbEx) when (!commitAttempted && !committed)
        {
            await RollbackAndClearAsync(tx, savedStorageKeys);
            var sqlState = (dbEx.InnerException as Npgsql.PostgresException)?.SqlState;
            uploadLogger.LogError(
                "Document upload database persistence failure (stage={Stage}, fileCount={FileCount}, totalBytes={TotalBytes}, exceptionType={ExceptionType}, sqlState={SqlState}, traceId={TraceId}).",
                stage, uploadedFileCount, uploadedTotalBytes, dbEx.GetType().Name, sqlState, traceId);
            return UseCaseResult<object>.ServerError("An unexpected server error occurred.", traceId);
        }
        finally
        {
            if (!committed && !commitAttempted && savedStorageKeys.Count > 0)
            {
                await DeleteSavedStorageKeysAsync(savedStorageKeys);
            }
            if (tx != null)
            {
                await tx.DisposeAsync();
            }
        }
    }

    private async Task RollbackAndClearAsync(IDbContextTransaction? tx, IReadOnlyList<string>? storageKeysToDelete)
    {
        if (tx != null)
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { }
        }
        db.ChangeTracker.Clear();

        if (storageKeysToDelete is { Count: > 0 })
        {
            await DeleteSavedStorageKeysAsync(storageKeysToDelete);
        }
    }

    private async Task DeleteSavedStorageKeysAsync(IReadOnlyList<string> storageKeys)
    {
        foreach (var key in storageKeys)
        {
            try
            {
                await fileStorage.DeleteAsync(key, CancellationToken.None);
            }
            catch
            {
                // Best-effort orphan cleanup during rollback
            }
        }
    }
}
