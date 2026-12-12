namespace ErrorCatalog.Tests;

public sealed class GeneratorTests
{
    [Fact]
    public void The_output_is_deterministic_LF_and_marked_generated()
    {
        using var workspace = Sales();

        var first = Generator.Generate(Workspace.Load(workspace.Backend));
        var second = Generator.Generate(Workspace.Load(workspace.Backend));

        Assert.Equal(first, second);
        Assert.All(first, file =>
        {
            Assert.DoesNotContain("\r", file.Value, StringComparison.Ordinal);
            Assert.EndsWith("\n", file.Value, StringComparison.Ordinal);
        });
        Assert.All(first.Where(file => !file.Key.EndsWith(".json", StringComparison.Ordinal)),
            file => Assert.Contains("Do not edit", file.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void Messages_files_are_not_marked_because_JSON_has_no_comments()
    {
        using var workspace = Sales();

        var files = Generator.Generate(Workspace.Load(workspace.Backend));

        Assert.StartsWith("{", files["frontend/src/shared/api/generated/errors/messages.en.json"], StringComparison.Ordinal);
    }

    [Fact]
    public void The_CSharp_definitions_nest_by_name_and_carry_kind_field_message_and_params()
    {
        using var workspace = Sales();

        var cs = workspace.Read("backend/Services/Sales/src/Sales.Domain/Errors/SalesErrorCodes.g.cs");

        Assert.Contains("namespace Sales.Domain.Errors;", cs, StringComparison.Ordinal);
        Assert.Contains("public static partial class SalesErrorCodes", cs, StringComparison.Ordinal);
        Assert.Contains("""
                    public static class Email
                    {
                        /// <summary>BUS-SAL-0001 (Conflict): Another customer already uses this email.</summary>
                        public static readonly global::BB.Domain.ErrorCode Taken = new(
                            "BUS-SAL-0001", "Customer.Email.Taken", global::BB.Domain.ErrorType.Conflict, "Email",
                            "Another customer already uses this email.");
                    }
            """.Replace("\r\n", "\n", StringComparison.Ordinal), cs, StringComparison.Ordinal);
        Assert.Contains("\"VAL-SAL-0001\", \"Customer.Name.TooLong\", global::BB.Domain.ErrorType.Validation, \"Name\",\n", cs, StringComparison.Ordinal);
        Assert.Contains("\"Name can be at most {max} characters.\", [\"max\"]);\n", cs, StringComparison.Ordinal);
    }

    [Fact]
    public void The_TypeScript_constants_nest_by_owner_and_name_and_list_the_codes()
    {
        using var workspace = Sales();

        var ts = workspace.Read("frontend/src/shared/api/generated/errors/errorCodes.ts");

        Assert.Contains("""
            export const ErrorCodes = {
              Sales: {
                Customer: {
                  Email: {
                    Taken: 'BUS-SAL-0001',
                  },
                  Name: {
                    TooLong: 'VAL-SAL-0001',
                  },
                },
              },
            } as const;
            """.Replace("\r\n", "\n", StringComparison.Ordinal), ts, StringComparison.Ordinal);
        Assert.Contains("export type ErrorCode =\n  | 'BUS-SAL-0001'\n  | 'VAL-SAL-0001';\n", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void An_owner_without_codes_gives_a_never_code_type()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();

        Assert.Contains("export type ErrorCode = never;", workspace.Read("frontend/src/shared/api/generated/errors/errorCodes.ts"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_message_bundles_use_i18next_placeholders_and_keep_Arabic_readable()
    {
        using var workspace = Sales();

        var ar = workspace.Read("frontend/src/shared/api/generated/errors/messages.ar.json");
        var en = workspace.Read("frontend/src/shared/api/generated/errors/messages.en.json");

        Assert.Contains("\"VAL-SAL-0001\": \"يمكن أن يكون الاسم {{max}} حرفًا على الأكثر.\"", ar, StringComparison.Ordinal);
        Assert.Contains("\"VAL-SAL-0001\": \"Name can be at most {{max}} characters.\"", en, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reference_page_lists_every_owner_and_each_code_with_its_HTTP_status()
    {
        using var workspace = Sales();

        var page = workspace.Read("docs/reference/ERROR-CATALOG.md");

        Assert.Contains("## PLT: Platform building blocks\n\nNo catalog yet.", page, StringComparison.Ordinal);
        Assert.Contains("| `BUS-SAL-0001` | `Customer.Email.Taken` | Conflict | 409 | `Email` | Another customer already uses this email. |", page, StringComparison.Ordinal);
        Assert.Contains("| `VAL-SAL-0001` | `Customer.Name.TooLong` | Validation | 400 | `Name` |", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_kind_has_one_HTTP_status() =>
        Assert.Equal(Enum.GetValues<BB.Domain.ErrorType>().Order(), Rules.HttpStatus.Keys.Order());

    private static TempWorkspace Sales()
    {
        var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSalesWithMessages("BUS", "Customer.Email.Taken", "Conflict", "Another customer already uses this email.",
            "يوجد عميل آخر يستخدم هذا البريد الإلكتروني.", "--field", "Email");
        workspace.AddSalesWithMessages("VAL", "Customer.Name.TooLong", "Validation", "Name can be at most {max} characters.",
            "يمكن أن يكون الاسم {max} حرفًا على الأكثر.", "--field", "Name");
        return workspace;
    }
}
