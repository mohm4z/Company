namespace ErrorCatalog.Tests;

public sealed class CommandsTests
{
    private const string SalesFolder = "backend/Services/Sales/src/Sales.Domain/Errors";

    [Fact]
    public void Init_creates_an_empty_catalog_registers_it_and_generates_every_file()
    {
        using var workspace = new TempWorkspace();

        workspace.InitSales();

        Assert.Contains($"\"catalog\": \"{TempWorkspace.SalesCatalog}\"", workspace.Read("backend/error-catalogs.json"), StringComparison.Ordinal);
        Assert.Contains("\"className\": \"SalesErrorCodes\"", workspace.Read($"{SalesFolder}/error-catalog.json"), StringComparison.Ordinal);
        Assert.True(workspace.Exists($"{SalesFolder}/SalesErrorCodes.g.cs"));
        Assert.True(workspace.Exists("frontend/src/shared/api/generated/errors/errorCodes.ts"));
        Assert.True(workspace.Exists("frontend/src/shared/api/generated/errors/messages.en.json"));
        Assert.True(workspace.Exists("frontend/src/shared/api/generated/errors/messages.ar.json"));
        Assert.True(workspace.Exists("docs/reference/ERROR-CATALOG.md"));
    }

    [Fact]
    public void Init_refuses_an_owner_that_is_not_registered()
    {
        using var workspace = new TempWorkspace();

        var exit = workspace.Run("init", "--owner", "XYZ", "--owner-name", "Xyz", "--catalog", "X/error-catalog.json",
            "--namespace", "X", "--class", "XErrorCodes");

        Assert.Equal(1, exit);
        Assert.Contains("not registered", workspace.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Add_allocates_numbers_per_category_from_0001()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();

        var first = workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict", "--field", "Email");
        var second = workspace.AddSales("BUS", "Customer.NotFound", "NotFound");
        var validation = workspace.AddSales("VAL", "Customer.Name.Required", "Validation", "--field", "Name");

        Assert.Equal(["BUS-SAL-0001", "BUS-SAL-0002", "VAL-SAL-0001"], new[] { first, second, validation });
    }

    [Fact]
    public void A_retired_number_is_never_given_again()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict");
        workspace.AddSales("BUS", "Customer.NotFound", "NotFound");

        Assert.Equal(0, workspace.Run("retire", "--code", "BUS-SAL-0002"));
        var next = workspace.AddSales("BUS", "Customer.Gone", "NotFound");

        Assert.Equal("BUS-SAL-0003", next);
        var catalog = workspace.Read($"{SalesFolder}/error-catalog.json");
        Assert.Contains("\"state\": \"retired\"", catalog, StringComparison.Ordinal);
        Assert.Contains("BUS-SAL-0002", catalog, StringComparison.Ordinal);
    }

    [Fact]
    public void A_retired_code_leaves_the_code_definitions_but_keeps_its_messages()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSalesWithMessages("BUS", "Customer.NotFound", "NotFound", "The customer was not found.", "العميل غير موجود.");

        workspace.Run("retire", "--code", "BUS-SAL-0001");

        Assert.DoesNotContain("BUS-SAL-0001", workspace.Read($"{SalesFolder}/SalesErrorCodes.g.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("BUS-SAL-0001", workspace.Read("frontend/src/shared/api/generated/errors/errorCodes.ts"), StringComparison.Ordinal);
        Assert.Contains("\"BUS-SAL-0001\": \"The customer was not found.\"", workspace.Read("frontend/src/shared/api/generated/errors/messages.en.json"), StringComparison.Ordinal);
        Assert.Contains("| retired |", workspace.Read("docs/reference/ERROR-CATALOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void Add_refuses_a_kind_the_category_does_not_allow_and_writes_nothing()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        var before = workspace.Read($"{SalesFolder}/error-catalog.json");

        var exit = workspace.Run("add", "--owner", "SAL", "--category", "VAL", "--name", "Customer.Email.Taken", "--kind", "Conflict",
            "--en", "Taken.", "--ar", "مستخدم.");

        Assert.Equal(1, exit);
        Assert.Contains("category VAL does not allow kind Conflict", workspace.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, workspace.Read($"{SalesFolder}/error-catalog.json"));
    }

    [Fact]
    public void Add_takes_the_params_from_the_english_placeholders()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();

        workspace.AddSalesWithMessages("VAL", "Customer.Name.TooLong", "Validation",
            "Name can be at most {max} characters.", "يمكن أن يكون الاسم {max} حرفًا على الأكثر.", "--field", "Name");

        var catalog = workspace.Read($"{SalesFolder}/error-catalog.json");
        Assert.Contains("\"params\": [\n        \"max\"\n      ]", catalog, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_refuses_a_name_already_used_by_the_owner()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict");

        var exit = workspace.Run("add", "--owner", "SAL", "--category", "BUS", "--name", "Customer.Email.Taken", "--kind", "Conflict",
            "--en", "Taken.", "--ar", "مستخدم.");

        Assert.Equal(1, exit);
        Assert.Contains("used by more than one code", workspace.Error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_option_is_refused_before_anything_is_written()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();

        var exit = workspace.Run("add", "--owner", "SAL", "--category", "BUS", "--name", "Customer.Gone", "--kind", "NotFound",
            "--en", "Gone.", "--ar", "غير موجود.", "--colour", "red");

        Assert.Equal(1, exit);
        Assert.Contains("Unknown option --colour", workspace.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("BUS-SAL", workspace.Read($"{SalesFolder}/error-catalog.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void Check_passes_when_current_also_with_CRLF_line_ends()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict");
        var ts = Path.Combine(workspace.Root, "frontend/src/shared/api/generated/errors/errorCodes.ts");
        File.WriteAllText(ts, File.ReadAllText(ts).Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Equal(0, workspace.Run("check"));
    }

    [Fact]
    public void Check_fails_when_a_generated_file_was_edited_or_is_missing()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict");
        File.AppendAllText(Path.Combine(workspace.Root, "docs/reference/ERROR-CATALOG.md"), "edited by hand\n");
        File.Delete(Path.Combine(workspace.Root, $"{SalesFolder}/SalesErrorCodes.g.cs"));

        var exit = workspace.Run("check");

        Assert.Equal(1, exit);
        Assert.Contains("docs/reference/ERROR-CATALOG.md", workspace.Error.ToString(), StringComparison.Ordinal);
        Assert.Contains("SalesErrorCodes.g.cs", workspace.Error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, workspace.Run("generate"));
        Assert.Equal(0, workspace.Run("check"));
    }

    [Fact]
    public void Generate_twice_writes_nothing_the_second_time()
    {
        using var workspace = new TempWorkspace();
        workspace.InitSales();
        workspace.AddSales("BUS", "Customer.Email.Taken", "Conflict");

        Assert.Equal(0, workspace.Run("generate"));

        Assert.EndsWith("Every generated file is current.", workspace.Output.ToString().TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_registered_catalog_that_does_not_exist_is_an_error()
    {
        using var workspace = new TempWorkspace("""
            { "owners": [ { "code": "SAL", "description": "Sales", "catalog": "Sales/error-catalog.json" } ] }
            """);

        var exit = workspace.Run("check");

        Assert.Equal(1, exit);
        Assert.Contains("does not exist", workspace.Error.ToString(), StringComparison.Ordinal);
    }
}
