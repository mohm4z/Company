using Workflow.Domain.Definitions.Validation;

namespace Workflow.TestSupport;

public static class GoldenDocuments
{
    public static string Read(string definitionKey) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Definitions", definitionKey + ".json"));

    public static ValidationCatalog Catalog { get; } = new()
    {
        Calendars = [new("*", "default")],
        PublishedDefinitionKeys = ["buying.purchase-approval", "people.leave-request", "people.balance-check"],
        Groups = [
            new("buying", "REQUESTERS", 1), new("buying", "AUDITORS", 1), new("buying", "BUYING_ADMINS", 1),
            new("buying", "FINANCE", 1), new("buying", "LEGAL", 1), new("buying", "DIRECTORS", 1),
            new("buying", "SUPERVISORS", 1), new("people", "ADMINS", 1),
        ],
    };
}
