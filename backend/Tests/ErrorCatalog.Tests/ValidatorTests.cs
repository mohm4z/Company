namespace ErrorCatalog.Tests;

public sealed class ValidatorTests
{
    [Theory]
    [InlineData("BUS-SAL-1", "does not match")]
    [InlineData("ERR-SAL-0001", "does not match")]
    [InlineData("bus-SAL-0001", "does not match")]
    [InlineData("BUS-INV-0001", "owner part is INV")]
    [InlineData("BUS-SAL-0000", "numbers start at 0001")]
    public void A_bad_code_is_refused(string code, string problem) =>
        AssertProblem(Entry(code: code), problem);

    [Theory]
    [InlineData("VAL", "NotFound")]
    [InlineData("BUS", "Validation")]
    [InlineData("SEC", "Conflict")]
    [InlineData("INT", "Validation")]
    [InlineData("SYS", "Forbidden")]
    public void A_category_allows_only_its_kinds(string category, string kind) =>
        AssertProblem(Entry(code: $"{category}-SAL-0001", kind: kind), $"category {category} does not allow kind {kind}");

    [Fact]
    public void An_unknown_kind_is_refused() =>
        AssertProblem(Entry(kind: "conflict"), "kind 'conflict' is not one of");

    [Theory]
    [InlineData("customer.Email.Taken")]
    [InlineData("Customer..Taken")]
    [InlineData("Customer.Email-Taken")]
    public void A_name_must_be_PascalCase_segments(string name) =>
        AssertProblem(Entry(name: name), "must be PascalCase segments");

    [Fact]
    public void A_segment_cannot_repeat_its_parent() =>
        AssertProblem(Entry(name: "Customer.Customer"), "repeats a segment");

    [Fact]
    public void A_field_must_be_PascalCase() =>
        AssertProblem(Entry(field: "email"), "field 'email' must be the request property name");

    [Fact]
    public void Both_messages_are_required()
    {
        AssertProblem(Entry(en: ""), "the en message is missing");
        AssertProblem(Entry(ar: " "), "the ar message is missing");
    }

    [Fact]
    public void The_Arabic_message_must_be_Arabic() =>
        AssertProblem(Entry(ar: "Taken."), "has no Arabic letter");

    [Fact]
    public void Placeholders_must_match_params_in_both_languages()
    {
        AssertProblem(Entry(en: "At most {max}.", ar: "على الأكثر {max}."), "params lists []");
        AssertProblem(Entry(en: "At most {max}.", ar: "على الأكثر.", parameters: ["max"]), "the ar message uses {}");
        AssertProblem(Entry(en: "At most {count}.", ar: "على الأكثر {count}.", parameters: ["max"]), "the en message uses {count}");
    }

    [Fact]
    public void A_stray_brace_is_refused() =>
        AssertProblem(Entry(en: "Use {Max} or }."), "brace that is not a {camelCase} placeholder");

    [Fact]
    public void An_unknown_state_is_refused() =>
        AssertProblem(Entry(state: "deleted"), "state 'deleted'");

    [Fact]
    public void Duplicate_codes_and_names_are_refused()
    {
        AssertProblem(Catalog(Entry(), Entry(name: "Customer.Other")), "code BUS-SAL-0001 is listed twice");
        AssertProblem(Catalog(Entry(), Entry(code: "BUS-SAL-0002")), "name Customer.Email.Taken is used by more than one code");
    }

    [Fact]
    public void A_gap_in_the_numbers_means_a_deleted_code() =>
        AssertProblem(Catalog(Entry(), Entry(code: "BUS-SAL-0003", name: "Customer.Other")), "0002 is missing");

    [Fact]
    public void A_name_cannot_be_both_a_code_and_a_group() =>
        AssertProblem(Catalog(Entry(name: "Customer"), Entry(code: "BUS-SAL-0002", name: "Customer.Email.Taken")),
            "name Customer is also the start of Customer.Email.Taken");

    [Fact]
    public void The_catalog_owner_must_match_the_registry()
    {
        var catalog = Catalog(Entry());
        catalog.Owner = "INV";

        AssertProblem(catalog, "the catalog says owner 'INV'");
    }

    [Theory]
    [InlineData("SA", "is not three upper-case letters")]
    [InlineData("INT", "is a category")]
    public void Owner_codes_are_three_letters_and_never_a_category(string code, string problem)
    {
        using var workspace = new TempWorkspace($$"""{ "owners": [ { "code": "{{code}}", "description": "X" } ] }""");

        Assert.Contains(Validator.Validate(Workspace.Load(workspace.Backend)), p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void A_valid_catalog_has_no_problem()
    {
        var catalog = Catalog(
            Entry(),
            Entry(code: "VAL-SAL-0001", name: "Customer.Name.TooLong", kind: "Validation", field: "Name",
                en: "Name can be at most {max} characters.", ar: "يمكن أن يكون الاسم {max} حرفًا على الأكثر.", parameters: ["max"]),
            Entry(code: "INT-SAL-0001", name: "Customer.TaxNumber.Rejected", kind: "Unprocessable", state: EntryStates.Retired));

        Assert.Empty(Problems(catalog));
    }

    private static CatalogEntry Entry(
        string code = "BUS-SAL-0001",
        string name = "Customer.Email.Taken",
        string kind = "Conflict",
        string? field = null,
        string en = "Another customer already uses this email.",
        string ar = "يوجد عميل آخر يستخدم هذا البريد الإلكتروني.",
        List<string>? parameters = null,
        string state = EntryStates.Active) =>
        new()
        {
            Code = code,
            Name = name,
            Kind = kind,
            Field = field,
            Message = new CatalogMessage { En = en, Ar = ar },
            Params = parameters,
            State = state,
        };

    private static Catalog Catalog(params CatalogEntry[] entries) => new()
    {
        Owner = "SAL",
        OwnerName = "Sales",
        Namespace = "Sales.Domain.Errors",
        ClassName = "SalesErrorCodes",
        Codes = [.. entries],
    };

    private static void AssertProblem(CatalogEntry entry, string problem) => AssertProblem(Catalog(entry), problem);

    private static void AssertProblem(Catalog catalog, string problem)
    {
        var problems = Problems(catalog);
        Assert.True(problems.Any(p => p.Contains(problem, StringComparison.Ordinal)),
            $"Expected a problem with '{problem}', got:\n{string.Join("\n", problems)}");
    }

    private static IReadOnlyList<string> Problems(Catalog catalog)
    {
        using var workspace = new TempWorkspace("""
            { "owners": [ { "code": "SAL", "description": "Sales", "catalog": "Sales/error-catalog.json" } ] }
            """);
        Workspace.Write(Path.Combine(workspace.Backend, "Sales", "error-catalog.json"), CatalogJson.Serialize(catalog));
        return Validator.Validate(Workspace.Load(workspace.Backend));
    }
}
