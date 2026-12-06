using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using sales_portal.core.Audit;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

/// <summary>
/// Storage stats and purge jobs. The job row keeps the criteria so a crash resumes by
/// re-selecting the still un-purged attachments; the worker deletes the files.
/// </summary>
public class ChatStorageService : IChatStorageService
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] AgeLabels = [">30d", ">90d", ">180d", ">365d"];
    private static readonly int[] AgeDays = [30, 90, 180, 365];

    private readonly IRepository<ChatAttachment> _attachments;
    private readonly IRepository<ChatPurgeJob> _jobs;
    private readonly IChatFileStore _files;
    private readonly IAuditWriter? _audit;

    public ChatStorageService(
        IRepository<ChatAttachment> attachments,
        IRepository<ChatPurgeJob> jobs,
        IChatFileStore files,
        IAuditWriter? audit = null)
    {
        _attachments = attachments;
        _jobs = jobs;
        _files = files;
        _audit = audit;
    }

    public async Task<ChatStorageStatsDto> GetStatsAsync(CancellationToken cancellationToken)
    {
        var live = await _attachments.GetAll().AsNoTracking()
            .Where(attachment => attachment.PurgedAt == null)
            .Select(attachment => new { attachment.Kind, attachment.SizeBytes, attachment.CreatedAt })
            .ToListAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var byAge = AgeDays.Select((days, index) =>
        {
            var cutoff = now.AddDays(-days);
            var matching = live.Where(item => item.CreatedAt < cutoff).ToList();
            return new AgeBucketDto
            {
                Label = AgeLabels[index],
                Files = matching.Count,
                Bytes = matching.Sum(item => item.SizeBytes)
            };
        }).ToList();

        var image = live.Where(item => item.Kind == ChatAttachmentKind.Image).ToList();
        var document = live.Where(item => item.Kind == ChatAttachmentKind.Document).ToList();

        return new ChatStorageStatsDto
        {
            TotalFiles = live.Count,
            TotalBytes = live.Sum(item => item.SizeBytes),
            DiskFreeBytes = _files.AvailableFreeBytes,
            DiskTotalBytes = _files.TotalDiskBytes,
            ByAge = byAge,
            ByKind = new KindUsageDto
            {
                Image = new UsageDto { Files = image.Count, Bytes = image.Sum(item => item.SizeBytes) },
                Document = new UsageDto { Files = document.Count, Bytes = document.Sum(item => item.SizeBytes) }
            }
        };
    }

    public async Task<ChatPurgePreviewDto> PreviewAsync(
        ChatPurgeCriteriaDto criteria, CancellationToken cancellationToken)
    {
        var normalized = Normalize(criteria);
        var matching = await Matching(normalized, DateTimeOffset.UtcNow)
            .Select(attachment => attachment.SizeBytes)
            .ToListAsync(cancellationToken);

        return new ChatPurgePreviewDto
        {
            Files = matching.Count,
            Bytes = matching.Sum()
        };
    }

    public async Task<ChatPurgeJobDto> StartPurgeAsync(
        Guid adminId, ChatPurgeRequestDto request, CancellationToken cancellationToken)
    {
        if (!request.Confirm)
        {
            throw new ChatException(400, "chat.unknown", "confirm must be true.");
        }

        var normalized = Normalize(request);
        var busy = await _jobs.GetAll().AsNoTracking()
            .AnyAsync(job => job.Status == ChatPurgeStatus.Queued || job.Status == ChatPurgeStatus.Running,
                cancellationToken);
        if (busy)
        {
            throw new ChatException(409, "chat.purge_in_progress", "A purge job is already running.");
        }

        var job = new ChatPurgeJob
        {
            RequestedBy = adminId,
            Criteria = JsonSerializer.Serialize(normalized, JsonOptions),
            Status = ChatPurgeStatus.Queued
        };
        await _jobs.AddAsync(job);
        await _jobs.SaveChangesAsync(cancellationToken);

        // Audited when requested too: a crash mid purge must still leave who asked and for what.
        _audit?.Enqueue(new AuditEntry
        {
            ActorUserId = adminId,
            Action = AuditActions.StoragePurge,
            Category = AuditActions.CategoryFor(AuditActions.StoragePurge),
            EntityType = "chat_storage",
            EntityId = job.Id,
            EntityLabel = "Chat storage purge",
            Description = "Requested a chat storage purge",
            HttpMethod = "POST",
            Path = "/api/chat/admin/storage/purge",
            StatusCode = 200,
            Details = new Dictionary<string, string> { ["criteria"] = job.Criteria }
        });

        return Map(job);
    }

    public async Task<ChatPurgeJobDto?> GetJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAll().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        return job is null ? null : Map(job);
    }

    public async Task RunPendingJobAsync(CancellationToken cancellationToken)
    {
        var job = await _jobs.GetAll()
            .Where(item => item.Status == ChatPurgeStatus.Queued || item.Status == ChatPurgeStatus.Running)
            .OrderBy(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null) return;

        job.Status = ChatPurgeStatus.Running;
        await _jobs.SaveChangesAsync(cancellationToken);

        try
        {
            var criteria = JsonSerializer.Deserialize<ChatPurgeCriteriaDto>(job.Criteria, JsonOptions)
                ?? new ChatPurgeCriteriaDto();

            if (job.FilesTotal == 0)
            {
                job.FilesTotal = await Matching(criteria, DateTimeOffset.UtcNow)
                    .CountAsync(cancellationToken);
                await _jobs.SaveChangesAsync(cancellationToken);
            }

            while (true)
            {
                var batch = await Matching(criteria, DateTimeOffset.UtcNow)
                    .OrderBy(attachment => attachment.CreatedAt)
                    .Take(200)
                    .ToListAsync(cancellationToken);
                if (batch.Count == 0) break;

                foreach (var attachment in batch)
                {
                    // A batch always finishes and is saved: a shutdown mid batch would otherwise
                    // lose the counters of files that are already gone.
                    job.BytesFreed += await _files.DeleteAsync(attachment.StorageKey, CancellationToken.None);
                    attachment.PurgedAt = DateTimeOffset.UtcNow;
                    job.FilesDone++;
                }

                await _jobs.SaveChangesAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
            }

            job.Status = ChatPurgeStatus.Completed;
            job.FinishedAt = DateTimeOffset.UtcNow;
            await _jobs.SaveChangesAsync(cancellationToken);

            _audit?.Enqueue(new AuditEntry
            {
                ActorUserId = job.RequestedBy,
                Action = AuditActions.StoragePurge,
                Category = AuditActions.CategoryFor(AuditActions.StoragePurge),
                EntityType = "chat_storage",
                EntityId = job.Id,
                EntityLabel = "Chat storage purge",
                Description = "Purged chat attachment files",
                HttpMethod = "JOB",
                Path = "/jobs/chat-purge",
                StatusCode = 200,
                Details = new Dictionary<string, string>
                {
                    ["criteria"] = job.Criteria,
                    ["files"] = job.FilesDone.ToString(),
                    ["bytes"] = job.BytesFreed.ToString()
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Leave the job running; the next start resumes it.
            throw;
        }
        catch (Exception exception)
        {
            job.Status = ChatPurgeStatus.Failed;
            // Never the raw message: it can contain storage paths or file names.
            job.Error = $"{exception.GetType().Name}: the purge failed. Retry it; it resumes where it stopped.";
            job.FinishedAt = DateTimeOffset.UtcNow;
            await _jobs.SaveChangesAsync(CancellationToken.None);

            _audit?.Enqueue(new AuditEntry
            {
                ActorUserId = job.RequestedBy,
                Action = AuditActions.StoragePurge,
                Category = AuditActions.CategoryFor(AuditActions.StoragePurge),
                EntityType = "chat_storage",
                EntityId = job.Id,
                EntityLabel = "Chat storage purge",
                Description = "Chat storage purge failed",
                Outcome = "failure",
                HttpMethod = "JOB",
                Path = "/jobs/chat-purge",
                StatusCode = 500,
                Details = new Dictionary<string, string> { ["error"] = exception.GetType().Name }
            });
            throw;
        }
    }

    /// <summary>The attachments a stored criteria matches; shared with the purge worker.</summary>
    public static IQueryable<ChatAttachment> Matching(
        IQueryable<ChatAttachment> source, ChatPurgeCriteriaDto criteria, DateTimeOffset now)
    {
        var cutoff = now.AddDays(-criteria.OlderThanDays);
        var query = source.Where(attachment =>
            attachment.PurgedAt == null && attachment.CreatedAt < cutoff);

        if (criteria.Kinds is { Count: > 0 } kinds)
        {
            var parsed = kinds.Select(ParseKind).Distinct().ToList();
            query = query.Where(attachment => parsed.Contains(attachment.Kind));
        }

        if (criteria.MinSizeBytes is { } minSize)
        {
            query = query.Where(attachment => attachment.SizeBytes >= minSize);
        }

        if (criteria.Scopes is { Count: > 0 } scopes)
        {
            var parsed = scopes.Select(ParseScope).Distinct().ToList();
            query = query.Where(attachment => parsed.Contains(attachment.Scope));
        }

        return query;
    }

    private IQueryable<ChatAttachment> Matching(ChatPurgeCriteriaDto criteria, DateTimeOffset now) =>
        Matching(_attachments.GetAll(), criteria, now);

    private static ChatPurgeCriteriaDto Normalize(ChatPurgeCriteriaDto criteria)
    {
        if (criteria.OlderThanDays < 7)
        {
            throw new ChatException(400, "chat.unknown", "olderThanDays must be at least 7.");
        }

        if (criteria.MinSizeBytes is < 0)
        {
            throw new ChatException(400, "chat.unknown", "minSizeBytes cannot be negative.");
        }

        var kinds = criteria.Kinds?.Select(kind => ParseKind(kind).ToString().ToLowerInvariant())
            .Distinct().ToList();
        var scopes = criteria.Scopes?.Select(scope => ParseScope(scope).ToString().ToLowerInvariant())
            .Distinct().ToList();

        return new ChatPurgeCriteriaDto
        {
            OlderThanDays = criteria.OlderThanDays,
            Kinds = kinds is { Count: > 0 } ? kinds : null,
            MinSizeBytes = criteria.MinSizeBytes,
            Scopes = scopes is { Count: > 0 } ? scopes : ["chat", "announcement"]
        };
    }

    private static ChatAttachmentKind ParseKind(string kind) =>
        Enum.TryParse<ChatAttachmentKind>(kind, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new ChatException(400, "chat.unknown", $"Unknown kind '{kind}'.");

    private static ChatAttachmentScope ParseScope(string scope) =>
        Enum.TryParse<ChatAttachmentScope>(scope, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new ChatException(400, "chat.unknown", $"Unknown scope '{scope}'.");

    public static ChatPurgeJobDto Map(ChatPurgeJob job) => new()
    {
        JobId = job.Id,
        Status = job.Status.ToString().ToLowerInvariant(),
        FilesTotal = job.FilesTotal,
        FilesDone = job.FilesDone,
        BytesFreed = job.BytesFreed,
        Error = job.Error
    };
}
