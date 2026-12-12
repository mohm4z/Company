using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Workflow.Infrastructure.Persistence.Migrations;

namespace Workflow.IntegrationTests;

/// <summary>
/// The conversion of the long texts copies data while the pods of the version before may still write, and Oracle
/// rolls nothing of a cut run back: every column is one block that reads what is there, and the old column loses its
/// name before it is copied (docs/WORKFLOW-PLAN.md §6.7).
/// </summary>
public sealed class LongTextMigrationTests
{
    [Fact]
    public void Each_column_is_converted_by_one_block_that_can_start_again_and_loses_no_write()
    {
        var blocks = new LongTexts().UpOperations;
        Assert.Equal(LongTexts.Columns.Length, blocks.Count);
        foreach (var ((table, column, required), operation) in LongTexts.Columns.Zip(blocks))
        {
            var sql = Assert.IsType<SqlOperation>(operation).Sql;
            Assert.DoesNotContain('\r', sql);
            Assert.StartsWith("DECLARE", sql, StringComparison.Ordinal);
            Assert.EndsWith("END;", sql, StringComparison.Ordinal);

            // It reads what is there, for this column, before any step.
            Assert.Contains($"TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'", sql, StringComparison.Ordinal);
            var steps = new[]
            {
                $"ADD (\"{column}_L\" NCLOB)",
                $"RENAME COLUMN \"{column}\" TO \"{column}_S\"",
                $"SET \"{column}_L\" = \"{column}_S\"",
                $"RENAME COLUMN \"{column}_L\" TO \"{column}\"",
                $"DROP COLUMN \"{column}_S\"",
            };
            var places = steps.Select(step => sql.IndexOf(step, StringComparison.Ordinal)).ToArray();
            Assert.DoesNotContain(-1, places);

            // The old column loses its name before it is copied, and is dropped only after the new one has the name.
            Assert.Equal(places.Order(), places);

            // The column the pods write is never dropped, and never copied from while they can still write it.
            Assert.DoesNotContain($"DROP COLUMN \"{column}\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain($"= \"{column}\"", sql, StringComparison.Ordinal);
            Assert.Equal(required, sql.Contains($"MODIFY (\"{column}\" NOT NULL)", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_migration_before_it_copies_no_data()
    {
        Assert.DoesNotContain(new Administration().UpOperations, operation => operation is SqlOperation);
    }
}
