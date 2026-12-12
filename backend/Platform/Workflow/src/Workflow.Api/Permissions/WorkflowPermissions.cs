using Platform.Authorization.Client.Manifest;

namespace Workflow.Api.Permissions;

/// <summary>
/// The sixteen permission codes declared by the Workflow service (<c>Module.Resource.Action</c>), same strings as the
/// frontend (docs/plans/WORKFLOW-PLAN.md §6.1). A code bounds what a caller may ever ask; the actor rule of the definition
/// then decides each case, task and action. Fifteen are required by endpoints; <see cref="CasesReadAll"/> is tested
/// inside the read rule and by no endpoint.
/// </summary>
public static class WorkflowPermissions
{
    public const string Service = "Workflow";

    public const string DefinitionsRead = "Workflow.Definitions.Read";
    public const string DefinitionsManage = "Workflow.Definitions.Manage";
    public const string DefinitionsPublish = "Workflow.Definitions.Publish";
    public const string CasesStart = "Workflow.Cases.Start";
    public const string CasesRead = "Workflow.Cases.Read";
    public const string CasesReadAll = Workflow.Application.Features.CaseService.ReadAllPermission;
    public const string CasesAct = "Workflow.Cases.Act";
    public const string CasesOperate = "Workflow.Cases.Operate";
    public const string TasksWork = "Workflow.Tasks.Work";
    public const string TasksAdminister = "Workflow.Tasks.Administer";
    public const string MessagesSend = "Workflow.Messages.Send";
    public const string JobsWork = "Workflow.Jobs.Work";
    public const string DirectoryManage = "Workflow.Directory.Manage";
    public const string SettingsManage = "Workflow.Settings.Manage";
    public const string OperationsRead = "Workflow.Operations.Read";
    public const string OperationsManage = "Workflow.Operations.Manage";

    /// <summary>The manifest of this service: codes with their English and Arabic names.</summary>
    public static void Declare(PermissionsRegistry registry) => registry
        .ForService(Service)
        .Add(DefinitionsRead, "View workflow definitions", "عرض تعريفات سير العمل",
            "List the definitions, open the document of a version and compare two versions.",
            "عرض قائمة التعريفات وفتح مستند أي إصدار ومقارنة إصدارين.")
        .Add(DefinitionsManage, "Manage workflow definitions", "إدارة تعريفات سير العمل",
            "Import, save, validate and delete drafts, and start a new version.",
            "استيراد المسودات وحفظها والتحقق منها وحذفها، وبدء إصدار جديد.")
        .Add(DefinitionsPublish, "Publish workflow definitions", "نشر تعريفات سير العمل",
            "Publish a validated draft and retire a published version.",
            "نشر مسودة تم التحقق منها وإيقاف إصدار منشور.")
        .Add(CasesStart, "Start cases", "بدء المعاملات",
            "Start a case of a published definition.",
            "بدء معاملة على تعريف منشور.")
        .Add(CasesRead, "View cases", "عرض المعاملات",
            "Open the cases one started or works on, with their steps, history and available actions.",
            "فتح المعاملات التي بدأها المستخدم أو يعمل عليها، مع خطواتها وسجلها والإجراءات المتاحة.")
        .Add(CasesReadAll, "View all cases", "عرض جميع المعاملات",
            "See every case, whoever started it or works on it.",
            "عرض كل المعاملات أياً كان من بدأها أو يعمل عليها.")
        .Add(CasesAct, "Act on cases", "تنفيذ إجراءات المعاملات",
            "Take an action that the current step offers on the case itself, outside any task.",
            "تنفيذ إجراء تتيحه الخطوة الحالية على المعاملة نفسها، خارج أي مهمة.")
        .Add(CasesOperate, "Control cases", "التحكم في المعاملات",
            "Cancel, suspend and resume a case, move it to another step and change its variables.",
            "إلغاء المعاملة وتعليقها واستئنافها ونقلها إلى خطوة أخرى وتعديل متغيراتها.")
        .Add(TasksWork, "Work on tasks", "العمل على المهام",
            "See one's tasks and queues; claim, release, delegate and complete tasks; set one's own availability.",
            "عرض مهام المستخدم وقوائم انتظاره، واستلام المهام وإعادتها وتفويضها وإنجازها، وتحديد فترات غيابه.")
        .Add(TasksAdminister, "Administer tasks", "إدارة المهام",
            "Reassign a task and act on a task that someone else holds.",
            "إعادة إسناد المهمة والتصرف في مهمة يحملها شخص آخر.")
        .Add(MessagesSend, "Send messages to cases", "إرسال الرسائل إلى المعاملات",
            "Deliver a named message that a case waits for, or that starts one.",
            "تسليم رسالة مسماة تنتظرها معاملة أو تبدأ بها معاملة جديدة.")
        .Add(JobsWork, "Perform jobs", "تنفيذ الأعمال الآلية",
            "Take jobs with a lease, then complete, fail or extend them.",
            "استلام الأعمال الآلية لمدة محددة، ثم إنجازها أو إعلان فشلها أو تمديد مدتها.")
        .Add(DirectoryManage, "Manage the people directory", "إدارة دليل الأشخاص",
            "Set a person's groups, manager, deputy and availability.",
            "تحديد مجموعات الشخص ومديره ونائبه وفترات غيابه.")
        .Add(SettingsManage, "Manage calendars and settings", "إدارة التقاويم والإعدادات",
            "Change the working calendars, the holidays and the settings of the engine.",
            "تعديل تقاويم العمل والعطل وإعدادات المحرك.")
        .Add(OperationsRead, "View operations", "عرض حالة التشغيل",
            "See the incidents, the migration plans and the status of timers, jobs and the outbox.",
            "عرض الحوادث وخطط الترحيل وحالة المؤقتات والأعمال الآلية وصندوق الصادر.")
        .Add(OperationsManage, "Manage operations", "إدارة التشغيل",
            "Resolve incidents, and plan and run the migration of running cases to another version.",
            "معالجة الحوادث، وتخطيط ترحيل المعاملات الجارية إلى إصدار آخر وتنفيذه.");
}
