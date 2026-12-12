using Microsoft.EntityFrameworkCore;
using Platform.Authorization.Client.Manifest;
using Sales.Api.Permissions;
using Sales.Application.Permissions;
using Sales.Infrastructure.Persistence;

namespace Sales.ArchitectureTests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md D11, D13 and the J4 reference decision: Sales.Api owns the job tables and declares the
/// job permissions, but never runs Hangfire. Sales.Infrastructure references BB.Jobs for the job definitions and the
/// EF configurations of JOB_RUNS / JOB_RUN_EVENTS / JOB_SCHEDULES; those must not pull Hangfire into the API's process.
/// </summary>
public class JobBoundaryTests
{
    [Fact]
    public void The_api_manifest_declares_the_job_permissions_in_English_and_Arabic()
    {
        var registry = new PermissionsRegistry();
        SalesPermissionManifest.Declare(registry);

        Assert.Equal(SalesPermissions.Service, registry.Service);
        Assert.Equal(
            [SalesPermissions.CustomersView, SalesPermissions.CustomersManage, SalesPermissions.JobsView, SalesPermissions.JobsManage],
            registry.Permissions.Select(p => p.Code));
        Assert.Equal(("Sales.Jobs.View", "Sales.Jobs.Manage"), (SalesPermissions.JobsView, SalesPermissions.JobsManage));

        var view = registry.Permissions.Single(p => p.Code == SalesPermissions.JobsView);
        var manage = registry.Permissions.Single(p => p.Code == SalesPermissions.JobsManage);
        Assert.Equal(("View background jobs", "عرض المهام الخلفية"), (view.DisplayNameEn, view.DisplayNameAr));
        Assert.Equal(("Manage background jobs", "إدارة المهام الخلفية"), (manage.DisplayNameEn, manage.DisplayNameAr));
        Assert.All(registry.Permissions, p => Assert.False(string.IsNullOrWhiteSpace(p.DescriptionAr)));
    }

    [Fact]
    public void Building_the_Sales_model_with_the_job_tables_does_not_load_Hangfire()
    {
        var before = HangfireAssemblies();
        var options = new DbContextOptionsBuilder<SalesDbContext>()
            .UseOracle("User Id=SALES;Password=unused;Data Source=localhost:1/NONE")
            .Options;

        using var db = new SalesDbContext(options);
        var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()).ToList();

        Assert.Contains("JOB_RUNS", tables);
        Assert.Contains("JOB_LOCK", tables);
        // Another test may have loaded Hangfire already; what matters is that this model never does.
        Assert.Empty(HangfireAssemblies().Except(before));
    }

    private static HashSet<string> HangfireAssemblies() =>
        [.. AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name!)
            .Where(name => name.StartsWith("Hangfire", StringComparison.Ordinal) || name == "BB.Jobs.OracleStorage")];
}
