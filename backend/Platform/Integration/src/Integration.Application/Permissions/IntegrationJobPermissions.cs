namespace Integration.Application.Permissions;

/// <summary>
/// The background-job permissions of Integration (docs/plans/INTEGRATION-PLAN.md I9, docs/plans/BACKGROUND-JOBS-PLAN.md §11): here,
/// so Integration.Worker (which enforces them on its job management API) and Integration.Api (which declares them in its
/// manifest) share the codes. Same strings as the frontend.
/// </summary>
public static class IntegrationJobPermissions
{
    /// <summary>See the jobs, their runs and their details.</summary>
    public const string JobsView = "Integration.Jobs.View";

    /// <summary>Run, run at, pause, resume, retry and cancel.</summary>
    public const string JobsManage = "Integration.Jobs.Manage";
}
