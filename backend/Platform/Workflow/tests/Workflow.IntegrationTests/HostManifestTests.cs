using System.Text.RegularExpressions;
using Platform.Authorization.Client.Manifest;
using Platform.Notification.Client.Topics;
using Workflow.Api.Permissions;

namespace Workflow.IntegrationTests;

/// <summary>
/// What the host publishes about itself at startup: its permissions (docs/plans/WORKFLOW-PLAN.md §6.1) and its realtime
/// topics. The registries refuse a malformed entry, so declaring into them is the same check the host passes.
/// </summary>
public partial class HostManifestTests
{
    private static readonly string[] PermissionsOfThePlan =
    [
        "Workflow.Definitions.Read",
        "Workflow.Definitions.Manage",
        "Workflow.Definitions.Publish",
        "Workflow.Cases.Start",
        "Workflow.Cases.Read",
        "Workflow.Cases.ReadAll",
        "Workflow.Cases.Act",
        "Workflow.Cases.Operate",
        "Workflow.Tasks.Work",
        "Workflow.Tasks.Administer",
        "Workflow.Messages.Send",
        "Workflow.Jobs.Work",
        "Workflow.Directory.Manage",
        "Workflow.Settings.Manage",
        "Workflow.Operations.Read",
        "Workflow.Operations.Manage",
    ];

    [Fact]
    public void Every_permission_of_the_plan_is_declared_and_no_other()
    {
        var registry = DeclaredPermissions();

        Assert.Equal("Workflow", registry.Service);
        Assert.Equal(16, PermissionsOfThePlan.Length);
        Assert.Equal(PermissionsOfThePlan.Order(StringComparer.Ordinal), registry.Permissions.Select(p => p.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_permission_has_an_English_and_an_Arabic_name_and_description()
    {
        Assert.All(DeclaredPermissions().Permissions, permission =>
        {
            Assert.False(string.IsNullOrWhiteSpace(permission.DescriptionEn), permission.Code);
            Assert.False(string.IsNullOrWhiteSpace(permission.DescriptionAr), permission.Code);
            Assert.DoesNotMatch(ArabicLetter(), permission.DisplayNameEn);
            Assert.DoesNotMatch(ArabicLetter(), permission.DescriptionEn);
            Assert.Matches(ArabicLetter(), permission.DisplayNameAr);
            Assert.Matches(ArabicLetter(), permission.DescriptionAr);
        });
    }

    [Fact]
    public void The_only_realtime_topic_is_tasks_for_those_who_work_on_tasks()
    {
        var topics = DeclaredRealtimeTopics();

        Assert.Equal("workflow", topics.Service);
        var tasks = Assert.Single(topics.Topics);
        Assert.Equal("workflow.tasks", tasks.Topic);
        Assert.Equal(new[] { "Workflow.Tasks.Work" }, tasks.Permissions);
    }

    [Fact]
    public void A_realtime_topic_asks_only_for_permissions_the_service_declares()
    {
        var permissions = DeclaredPermissions();

        Assert.All(
            DeclaredRealtimeTopics().Topics.SelectMany(topic => topic.Permissions),
            permission => Assert.True(permissions.IsDeclared(permission), permission));
    }

    private static PermissionsRegistry DeclaredPermissions()
    {
        var registry = new PermissionsRegistry();
        WorkflowPermissions.Declare(registry);
        return registry;
    }

    private static RealtimeTopicsRegistry DeclaredRealtimeTopics()
    {
        var topics = new RealtimeTopicsRegistry(WorkflowRealtimeTopics.Service);
        WorkflowRealtimeTopics.Declare(topics);
        return topics;
    }

    [GeneratedRegex(@"\p{IsArabic}")]
    private static partial Regex ArabicLetter();
}
