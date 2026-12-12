using BB.Jobs.Definitions;
using BB.Jobs.Hosting;

namespace BB.Jobs;

/// <summary>Names and definitions every worker shares.</summary>
public static class PlatformJobs
{
    /// <summary><c>&lt;service&gt;.jobs.history-purge</c>: the run-history purge that every worker runs.</summary>
    public static string HistoryPurgeId(string serviceName) => $"{serviceName}.jobs.history-purge";

    /// <summary>
    /// <c>&lt;service&gt;.diagnostics.fail</c>: the job that fails on purpose (Development and test stages only, never in
    /// Production; <see cref="Diagnostics.JobDiagnostics"/>).
    /// </summary>
    public static string DiagnosticFailId(string serviceName) => $"{serviceName}.diagnostics.fail";

    /// <summary>
    /// The JOB_LOCK rows a worker needs (<c>new JobLockConfiguration(PlatformJobs.LockNames("sales", SalesJobs.All))</c>
    /// in the service's DbContext): every definition that does not allow concurrent runs, and the history purge.
    /// </summary>
    public static string[] LockNames(string serviceName, IEnumerable<JobDefinition> definitions) =>
        [.. definitions.Where(d => !d.AllowConcurrent).Select(d => d.Id).Append(HistoryPurgeId(serviceName)).Distinct(StringComparer.Ordinal)];

    /// <summary>The connection string a worker uses unless <c>Jobs:Storage:ConnectionStringName</c> names one: <c>SalesDb</c> for <c>sales</c>.</summary>
    public static string DefaultConnectionStringName(string serviceName) =>
        string.Concat(serviceName.Split('-').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..])) + "Db";

    internal static JobDefinition HistoryPurge(string serviceName, JobHistorySettings settings) => new()
    {
        Id = HistoryPurgeId(serviceName),
        Name = "Purge job history",
        NameAr = "حذف سجل المهام القديم",
        Description = $"Deletes job runs and their events older than the retention ({settings.Days} days by default).",
        DescriptionAr = $"يحذف تشغيلات المهام وأحداثها الأقدم من مدة الاحتفاظ ({settings.Days} يومًا افتراضيًا).",
        Kind = JobKind.Recurring,
        Cron = settings.PurgeCron,
        Retries = 2,
        Timeout = TimeSpan.FromHours(1),
    };

    internal static JobDefinition DiagnosticFail(string serviceName) => new()
    {
        Id = DiagnosticFailId(serviceName),
        Name = "Diagnostics: fail on purpose",
        NameAr = "تشخيص: فشل متعمد",
        Description = "Test job (not in production): works for the given seconds, then fails on the first attempts as asked and succeeds after them. Checks error ids, retries and the retry button.",
        DescriptionAr = "مهمة اختبار (ليست في بيئة الإنتاج): تعمل للمدة المحددة بالثواني، ثم تفشل في المحاولات الأولى المطلوبة وتنجح بعدها. لفحص معرّفات الأخطاء وإعادة المحاولة وزر إعادة المحاولة.",
        Kind = JobKind.OnDemand,
        // Two automatic retries 5 s apart: FailTimes 3 (the default) ends Failed after three attempts, and an operator
        // retry (attempt 4) succeeds.
        Retries = 2,
        RetryDelaysSeconds = [5],
        // Several runs may overlap (no JOB_LOCK row needed: the service's migrations know nothing of this job).
        AllowConcurrent = true,
        Timeout = TimeSpan.FromMinutes(15),
    };
}
