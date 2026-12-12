using BB.Jobs;
using BB.Jobs.Definitions;

namespace Integration.Infrastructure.Jobs;

/// <summary>
/// The background job definitions of Integration (docs/plans/INTEGRATION-PLAN.md §10 "Retention", D21, phase I9).
/// <c>Integration.Worker</c> registers each with its job class; they live here, next to
/// <see cref="Persistence.IntegrationDbContext"/>, because the context seeds one JOB_LOCK row per non-concurrent
/// definition (<see cref="LockNames"/>) and the EF migration that adds a definition adds its row. Ids are stored in
/// runs, schedules and queued jobs: <b>never rename one</b> once released. Times are after Sales' (02:00, 02:30) and
/// Inventory's (02:15) jobs, so no two purges load Oracle at the same minute.
/// </summary>
public static class IntegrationJobs
{
    /// <summary>Lower-case service name: the prefix of every id and the <c>service</c> tag of the job metrics.</summary>
    public const string Service = "integration";

    public const string PurgeCallsId = "integration.calls.purge";
    public const string PurgeHistoryId = "integration.history.purge";
    public const string PurgeMessagesId = "integration.messaging.purge";

    /// <summary><c>integration.calls.purge</c> (D19): INT_CALLS older than 30 days, daily at 02:45 UTC.</summary>
    public static readonly JobDefinition PurgeCalls = new()
    {
        Id = PurgeCallsId,
        Name = "Purge the calls log",
        NameAr = "حذف سجل الاستدعاءات القديم",
        Description = "Deletes calls-log entries (sync calls, async attempts, inbound webhooks and queries, with their masked bodies) older than the given number of days, in batches.",
        DescriptionAr = "يحذف سجلات الاستدعاءات (الاستدعاءات المتزامنة ومحاولات الطلبات غير المتزامنة والرسائل والاستعلامات الواردة مع محتواها المخفي) الأقدم من عدد الأيام المحدد، على دفعات.",
        Kind = JobKind.Recurring,
        Cron = "45 2 * * *",
        TimeZone = "UTC",
        Retries = 3,
        Timeout = TimeSpan.FromHours(1),
    };

    /// <summary>
    /// <c>integration.history.purge</c> (§10): finished INT_ASYNC_REQUESTS and handled INT_INBOUND_MESSAGES older than 90
    /// days, with their operator actions, daily at 03:00 UTC.
    /// </summary>
    public static readonly JobDefinition PurgeHistory = new()
    {
        Id = PurgeHistoryId,
        Name = "Purge integration history",
        NameAr = "حذف سجل التكامل القديم",
        Description = "Deletes finished async requests (succeeded, failed or cancelled) and handled inbound messages older than the given number of days, with their actions, in batches. Requests still to be sent and messages not handled yet are kept.",
        DescriptionAr = "يحذف الطلبات غير المتزامنة المنتهية (الناجحة أو الفاشلة أو الملغاة) والرسائل الواردة المعالجة الأقدم من عدد الأيام المحدد مع إجراءاتها، على دفعات. تبقى الطلبات التي لم تُرسل بعد والرسائل التي لم تُعالج.",
        Kind = JobKind.Recurring,
        Cron = "0 3 * * *",
        TimeZone = "UTC",
        Retries = 3,
        Timeout = TimeSpan.FromHours(1),
    };

    /// <summary>
    /// <c>integration.messaging.purge</c> (docs/plans/BACKGROUND-JOBS-PLAN.md D17): published OUTBOX_MESSAGES and handled
    /// INBOX_MESSAGES rows older than 7 days, daily at 03:15 UTC.
    /// </summary>
    public static readonly JobDefinition PurgeMessages = new()
    {
        Id = PurgeMessagesId,
        Name = "Purge processed messages",
        NameAr = "حذف الرسائل المعالجة",
        Description = "Deletes outbox messages already sent to Kafka and inbox entries of handled messages that are older than the given number of days, in batches.",
        DescriptionAr = "يحذف رسائل الصندوق الصادر التي أُرسلت إلى Kafka وسجلات الرسائل الواردة المعالجة الأقدم من عدد الأيام المحدد، على دفعات.",
        Kind = JobKind.Recurring,
        Cron = "15 3 * * *",
        TimeZone = "UTC",
        Retries = 3,
        Timeout = TimeSpan.FromHours(1),
    };

    /// <summary>Every Integration definition (the history purge of runs, <c>integration.jobs.history-purge</c>, is added by BB.Jobs).</summary>
    public static IReadOnlyList<JobDefinition> All { get; } = [PurgeCalls, PurgeHistory, PurgeMessages];

    /// <summary>The JOB_LOCK rows Integration needs: every non-concurrent definition and the run-history purge.</summary>
    public static string[] LockNames => PlatformJobs.LockNames(Service, All);
}
