using System.Reflection;
using BB.Jobs.OracleStorage.Tests.Support;
using Dapper;
using Hangfire.Oracle.Core.Schema;

namespace BB.Jobs.OracleStorage.Tests;

/// <summary>
/// PR 9 review finding 9: the installer reads the installed version before its first change, refuses a newer schema
/// untouched, and writes the version marker of a supported upgrade only after the version's objects are verified.
/// </summary>
public sealed class SchemaVersionGuardTests
{
    private const int Current = OracleSchemaManager.CurrentSchemaVersion;

    [OracleFact]
    public void A_newer_schema_is_refused_with_its_objects_and_version_marker_unchanged()
    {
        var p = OracleTestDatabase.NewPrefix();
        try
        {
            using (var db = OracleTestDatabase.Open())
            {
                OracleSchemaManager.EnsureSchemaCreated(db, p);

                // What a newer build might have done: dropped an index and a sequence this build would recreate, added
                // a column, and stamped its own version.
                db.Execute($"DROP INDEX IX_{p}JOB_QUEUE_JOB_ID");
                db.Execute($"DROP SEQUENCE {p}LIST_SEQ");
                db.Execute($"ALTER TABLE {p}JOB ADD FUTURE_FLAG NUMBER(1)");
                db.Execute(
                    $"UPDATE {p}HASH SET VALUE = :pValue WHERE KEY_NAME = 'schema:version' AND FIELD = 'Version'",
                    new { pValue = (Current + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            }

            var before = Snapshot(p);

            using (var db = OracleTestDatabase.Open())
            {
                var error = Assert.Throws<SchemaVersionNotSupportedException>(() => OracleSchemaManager.EnsureSchemaCreated(db, p));
                Assert.Equal(Current + 1, error.InstalledVersion);
                Assert.Contains($"schema version {Current + 1}", error.Message, StringComparison.Ordinal);
                Assert.Contains($"version {Current} at most", error.Message, StringComparison.Ordinal);
            }

            // The storage's own start-up install refuses it the same way.
            Assert.Throws<SchemaVersionNotSupportedException>(() => OracleTestDatabase.CreateStorage(p).Dispose());

            Assert.Equal(before, Snapshot(p));
            using (var db = OracleTestDatabase.Open())
            {
                Assert.Equal(Current + 1, OracleSchemaManager.GetSchemaVersion(db, p));
            }
        }
        finally
        {
            OracleTestDatabase.Drop(p);
            using var db = OracleTestDatabase.Open();
            db.Execute($"BEGIN EXECUTE IMMEDIATE 'DROP SEQUENCE {p}LIST_SEQ'; EXCEPTION WHEN OTHERS THEN NULL; END;");
        }
    }

    [OracleFact]
    public void An_unreadable_version_marker_is_refused_unchanged()
    {
        var p = OracleTestDatabase.NewPrefix();
        try
        {
            using (var db = OracleTestDatabase.Open())
            {
                OracleSchemaManager.EnsureSchemaCreated(db, p);
                db.Execute($"UPDATE {p}HASH SET VALUE = 'v4-beta' WHERE KEY_NAME = 'schema:version' AND FIELD = 'Version'");
            }

            var before = Snapshot(p);
            using (var db = OracleTestDatabase.Open())
            {
                var error = Assert.Throws<SchemaVersionNotSupportedException>(() => OracleSchemaManager.EnsureSchemaCreated(db, p));
                Assert.Null(error.InstalledVersion);
            }

            Assert.Equal(before, Snapshot(p));
        }
        finally
        {
            OracleTestDatabase.Drop(p);
        }
    }

    [OracleFact]
    public void A_supported_upgrade_stamps_the_current_version_and_a_second_run_changes_nothing()
    {
        var p = OracleTestDatabase.NewPrefix();
        try
        {
            using (var db = OracleTestDatabase.Open())
            {
                Install103(db, p, markerVersion: 1);
                Assert.Equal(1, OracleSchemaManager.GetSchemaVersion(db, p));

                OracleSchemaManager.EnsureSchemaCreated(db, p);
                Assert.Equal(Current, OracleSchemaManager.GetSchemaVersion(db, p));
            }

            var objects = OracleTestDatabase.Objects(p);
            Assert.Contains("INDEX UX_" + p + "JOB_PARAMETER_JOB_NAME", objects);
            Assert.Contains("INDEX IX_" + p + "JOB_QUEUE_JOB_ID", objects);
            Assert.DoesNotContain("INDEX IX_" + p + "JOB_PARAMETER_JOB_NAME", objects);
            var upgraded = Snapshot(p);
            Assert.Contains($"{p}DISTRIBUTED_LOCK.OWNER_ID NVARCHAR2(36) N", upgraded);
            Assert.Contains($"{p}DISTRIBUTED_LOCK.RESOURCE_NAME NVARCHAR2(255) N", upgraded);
            Assert.Contains($"{p}SERVER.ID NVARCHAR2(200) N", upgraded);

            // Idempotent: the same objects, columns and marker row (same id, same value).
            using (var db = OracleTestDatabase.Open())
            {
                OracleSchemaManager.EnsureSchemaCreated(db, p);
                Assert.Equal(Current, OracleSchemaManager.GetSchemaVersion(db, p));
            }

            Assert.Equal(upgraded, Snapshot(p));
        }
        finally
        {
            OracleTestDatabase.Drop(p);
        }
    }

    [OracleFact]
    public void An_upgrade_that_cannot_complete_keeps_the_old_version_marker()
    {
        var p = OracleTestDatabase.NewPrefix();
        try
        {
            using (var db = OracleTestDatabase.Open())
            {
                Install103(db, p, markerVersion: 1);

                // A table squats on a sequence name: CREATE SEQUENCE fails with ORA-00955, which the install script
                // tolerates, so only the verification notices that the sequence is missing.
                db.Execute($"DROP SEQUENCE {p}LIST_SEQ");
                db.Execute($"CREATE TABLE {p}LIST_SEQ (X NUMBER)");

                var error = Assert.Throws<InvalidOperationException>(() => OracleSchemaManager.EnsureSchemaCreated(db, p));
                Assert.Contains(p + "LIST_SEQ", error.Message, StringComparison.Ordinal);
                Assert.Contains("version marker was not written", error.Message, StringComparison.Ordinal);
                Assert.Equal(1, OracleSchemaManager.GetSchemaVersion(db, p));
            }
        }
        finally
        {
            OracleTestDatabase.Drop(p);
            using var db = OracleTestDatabase.Open();
            db.Execute($"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {p}LIST_SEQ PURGE'; EXCEPTION WHEN OTHERS THEN NULL; END;");
        }
    }

    /// <summary>The 1.0.3 objects, with a version marker as a later build would have written it.</summary>
    private static void Install103(Oracle.ManagedDataAccess.Client.OracleConnection db, string prefix, int markerVersion)
    {
        foreach (var statement in OracleSchemaManager.SplitStatements(Load103Script().Replace("HF_", prefix, StringComparison.Ordinal)))
        {
            db.Execute(statement);
        }

        db.Execute(
            $@"INSERT INTO {prefix}HASH (ID, KEY_NAME, FIELD, VALUE)
               VALUES ({prefix}HASH_SEQ.NEXTVAL, 'schema:version', 'Version', :pValue)",
            new { pValue = markerVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }

    /// <summary>The prefix's objects, every column with type, length and nullability, and the version marker row.</summary>
    private static IReadOnlyList<string> Snapshot(string prefix)
    {
        using var db = OracleTestDatabase.Open();
        var pattern = prefix.Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var columns = db.Query<string>(
            @"SELECT TABLE_NAME || '.' || COLUMN_NAME || ' ' || DATA_TYPE
                     || CASE WHEN CHAR_LENGTH > 0 THEN '(' || CHAR_LENGTH || ')' END || ' ' || NULLABLE
              FROM USER_TAB_COLUMNS WHERE TABLE_NAME LIKE :pPattern ESCAPE '\'
              ORDER BY TABLE_NAME, COLUMN_NAME",
            new { pPattern = pattern });
        var marker = db.Query<string>(
            $"SELECT 'marker ' || ID || '=' || VALUE FROM {prefix}HASH WHERE KEY_NAME = 'schema:version' AND FIELD = 'Version'");
        return OracleTestDatabase.Objects(prefix).Concat(columns).Concat(marker).ToList();
    }

    private static string Load103Script()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BB.Jobs.OracleStorage.Tests.Install-1.0.3.sql")
            ?? throw new InvalidOperationException("The 1.0.3 script is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
