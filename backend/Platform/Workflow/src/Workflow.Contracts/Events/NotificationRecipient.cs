namespace Workflow.Contracts.Events;

/// <summary>One person a <see cref="TaskNotificationRequested"/> names.</summary>
/// <param name="Subject">The person: the platform user id.</param>
public sealed record NotificationRecipient(Guid Subject);
