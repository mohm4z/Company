using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.Bindings;
using Integration.Application.Features.Connections;
using Integration.Application.Features.Inbound;
using Integration.Application.Features.Partners;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.InboundMessages.Enums;
using Integration.Domain.Partners;

namespace Integration.Application.Features.Access;

/// <summary>
/// What the caller may do in the management API, from their permissions (docs/plans/INTEGRATION-PLAN.md §14). The DTOs'
/// <c>actions</c> come from it, so the React module shows only the buttons that will work; the server still checks every
/// change on its own.
/// </summary>
public sealed record IntegrationAccess(bool CanManage, bool CanManageSecrets, bool CanReplay, bool CanViewPayloads)
{
    public static IntegrationAccess ReadOnly { get; } = new(false, false, false, false);

    public ConnectionAccess Connection => new(CanManage, CanManageSecrets);
}

/// <summary>Names of the <c>actions</c> on the DTOs other than connections (<see cref="ConnectionActions"/>).</summary>
public static class IntegrationActions
{
    public const string Replay = "replay";
    public const string Cancel = "cancel";
    public const string Edit = "edit";
    public const string Enable = "enable";
    public const string Disable = "disable";
    public const string CreateKey = "createKey";
    public const string Revoke = "revoke";
    public const string ViewPayloads = "viewPayloads";

    private static readonly string[] None = [];

    public static AsyncRequestDto For(AsyncRequestDto request, IntegrationAccess access)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(access);
        var actions = new List<string>(2);
        if (access.CanReplay && request.State == AsyncRequestState.Failed)
        {
            actions.Add(Replay);
        }

        if (access.CanReplay && request.State is AsyncRequestState.Pending or AsyncRequestState.WaitingRetry or AsyncRequestState.Paused)
        {
            actions.Add(Cancel);
        }

        if (access.CanViewPayloads)
        {
            actions.Add(ViewPayloads);
        }

        return request with { Actions = actions.Count == 0 ? None : actions };
    }

    public static InboundMessageDto For(InboundMessageDto message, IntegrationAccess access)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(access);
        var actions = new List<string>(2);
        if (access.CanReplay && message.State == InboundMessageState.Failed)
        {
            actions.Add(Replay);
        }

        if (access.CanViewPayloads)
        {
            actions.Add(ViewPayloads);
        }

        return message with { Actions = actions.Count == 0 ? None : actions };
    }

    public static PartnerDto For(PartnerDto partner, IntegrationAccess access)
    {
        ArgumentNullException.ThrowIfNull(partner);
        ArgumentNullException.ThrowIfNull(access);
        var actions = new List<string>(3);
        if (access.CanManage)
        {
            actions.Add(partner.Enabled ? Disable : Enable);
            actions.Add(Edit);
        }

        if (access.CanManageSecrets && partner.Keys.Count(k => k.Active) < PartnerErrors.MaxActiveKeys)
        {
            actions.Add(CreateKey);
        }

        return partner with
        {
            Actions = actions.Count == 0 ? None : actions,
            Keys = [.. partner.Keys.Select(k => k with { Actions = access.CanManageSecrets && k.RevokedAtUtc is null ? [Revoke] : None })],
        };
    }

    public static BindingDto For(BindingDto binding, IntegrationAccess access)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(access);
        return binding with { Actions = access.CanManage ? [Edit] : None };
    }
}
