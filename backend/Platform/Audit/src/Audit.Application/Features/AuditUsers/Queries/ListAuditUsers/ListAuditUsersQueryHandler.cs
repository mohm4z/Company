using Audit.Application.Features.AuditUsers.Queries;
using Audit.Domain.Errors;
using BB.Domain;

namespace Audit.Application.Features.AuditUsers.Queries.ListAuditUsers;

/// <summary>Handles <see cref="ListAuditUsersQuery"/>, ordered by user name.</summary>
public sealed class ListAuditUsersQueryHandler(IAuditUserReadStore store)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;

    public static readonly Error LimitError = AuditErrorCodes.User.Limit.OutOfRange.ToError(("max", MaxLimit));

    public async Task<Result<IReadOnlyList<AuditUserDto>>> Handle(ListAuditUsersQuery query, CancellationToken cancellationToken)
    {
        if (query.Limit is < 1 or > MaxLimit)
        {
            return LimitError;
        }

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        return Result.Success(await store.SearchAsync(search, query.Limit, cancellationToken));
    }
}
