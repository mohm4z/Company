using BB.Jobs;
using BB.Jobs.Definitions;

namespace Sales.Infrastructure.Jobs;

/// <summary>
/// The background job definitions of Sales (docs/plans/BACKGROUND-JOBS-PLAN.md §7 "Definition"). <c>Sales.Worker</c> registers
/// each with its job class; they live here, next to <see cref="Persistence.SalesDbContext"/>, because the context seeds
/// one JOB_LOCK row per non-concurrent definition (<see cref="LockNames"/>) and the EF migration that adds a definition
/// adds its row. Ids are stored in runs, schedules and queued jobs: <b>never rename one</b> once released.
/// </summary>
public static class SalesJobs
{
    /// <summary>Lower-case service name: the prefix of every id and the <c>service</c> tag of the job metrics.</summary>
    public const string Service = "sales";

    public const string PurgeMessagesId = "sales.messaging.purge";

    /// <summary>
    /// <c>sales.messaging.purge</c> (D17): published OUTBOX_MESSAGES and old INBOX_MESSAGES rows, in batches, daily at
    /// 02:00 UTC.
    /// </summary>
    public static readonly JobDefinition PurgeMessages = new()
    {
        Id = PurgeMessagesId,
        Name = "Purge processed messages",
        NameAr = "حذف الرسائل المعالجة",
        Description = "Deletes outbox messages already sent to Kafka and inbox entries of handled messages that are older than the given number of days, in batches.",
        DescriptionAr = "يحذف رسائل الصندوق الصادر التي أُرسلت إلى Kafka وسجلات الرسائل الواردة المعالجة الأقدم من عدد الأيام المحدد، على دفعات.",
        Kind = JobKind.Recurring,
        Cron = "0 2 * * *",
        TimeZone = "UTC",
        Retries = 3,
        Timeout = TimeSpan.FromHours(1),
    };

    /// <summary>Every Sales definition (the history purge, <c>sales.jobs.history-purge</c>, is added by BB.Jobs).</summary>
    public static IReadOnlyList<JobDefinition> All { get; } = [PurgeMessages];

    /// <summary>The JOB_LOCK rows Sales needs: every non-concurrent definition and the history purge.</summary>
    public static string[] LockNames => PlatformJobs.LockNames(Service, All);
}
