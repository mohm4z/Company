using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using OpenIddict.EntityFrameworkCore.Models;

namespace Identity.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps OpenIddict's entities to Oracle the way the rest of the schema is named (phase 0 spike, docs/plans/AUTH-PLAN.md §13):
/// tables OIDC_*, upper snake case columns, keys and indexes, and NCLOB for every unbounded string. Oracle would map
/// those to NVARCHAR2(2000), and an authorization-code payload (~3.5 KB) fails with ORA-12899.
/// </summary>
internal static class OpenIddictOracleMapping
{
    private static readonly Dictionary<Type, string> Tables = new()
    {
        [typeof(OpenIddictEntityFrameworkCoreApplication)] = "OIDC_APPLICATIONS",
        [typeof(OpenIddictEntityFrameworkCoreAuthorization)] = "OIDC_AUTHORIZATIONS",
        [typeof(OpenIddictEntityFrameworkCoreScope)] = "OIDC_SCOPES",
        [typeof(OpenIddictEntityFrameworkCoreToken)] = "OIDC_TOKENS",
    };

    public static void Apply(ModelBuilder modelBuilder)
    {
        foreach (var (clrType, table) in Tables)
        {
            var entity = modelBuilder.Model.FindEntityType(clrType)
                ?? throw new InvalidOperationException($"OpenIddict entity {clrType.Name} is not in the model: call UseOpenIddict() first.");
            entity.SetTableName(table);
            Rename(entity);
        }
    }

    private static void Rename(IMutableEntityType entity)
    {
        foreach (var property in entity.GetProperties())
        {
            property.SetColumnName(ToUpperSnake(property.Name));
            if (property.ClrType == typeof(string) && property.GetMaxLength() is null && !property.IsKey() && !property.IsForeignKey())
            {
                property.SetColumnType("NCLOB");
            }
        }

        foreach (var key in entity.GetKeys())
        {
            key.SetName(ToUpperSnake(key.GetName()!));
        }

        foreach (var foreignKey in entity.GetForeignKeys())
        {
            foreignKey.SetConstraintName(ToUpperSnake(foreignKey.GetConstraintName()!));
        }

        foreach (var index in entity.GetIndexes())
        {
            index.SetDatabaseName(ToUpperSnake(index.GetDatabaseName()!));
        }
    }

    /// <summary><c>ApplicationId</c> → <c>APPLICATION_ID</c>; names already in upper case keep their underscores.</summary>
    internal static string ToUpperSnake(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
            {
                builder.Append('_');
            }

            builder.Append(char.ToUpperInvariant(name[i]));
        }

        return builder.ToString();
    }
}
