namespace AuthZ.Contracts.Events;

/// <summary>
/// Integration event: everything a user may do now, the union of the permissions of all their roles (docs/plans/AUTH-PLAN.md §7).
/// Sent on the compacted topic <see cref="Topics.EffectivePermissions"/> with key = user id, so the latest snapshot of each
/// user is all a service needs. A disabled user gets an empty list.
/// </summary>
/// <param name="Version">Grows with every snapshot of the same user; a consumer ignores a lower version than the one it has.</param>
public sealed record EffectivePermissionsSnapshot(Guid UserId, IReadOnlyList<string> Permissions, long Version, DateTime OccurredAtUtc);
