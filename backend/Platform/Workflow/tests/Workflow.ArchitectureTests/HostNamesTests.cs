namespace Workflow.ArchitectureTests;

/// <summary>
/// What the scan behind <c>engine_source_names_no_host</c> finds and what it lets through. The names here are invented
/// (the owners of the plan's examples, and one of two words): the scan is the same whatever the folders under
/// backend/Services are called.
/// </summary>
public class HostNamesTests
{
    private static readonly HostNames Hosts = new(["Buying", "PeopleDesk"]);

    [Theory]
    [InlineData("// the buying team decides", "buying")]
    [InlineData("Buying", "Buying")]
    [InlineData("see BUYING.", "BUYING")]
    [InlineData("consumer.Subscribe(\"buying.requests.v1\");", "buying")]
    [InlineData("\"permission\": \"Buying.Requests.Approve\"", "Buying")]
    [InlineData("the desk of peopledesk and of PeopleDesk", "peopledesk", "PeopleDesk")]
    public void A_name_is_found_as_a_whole_word_in_any_letter_case(string text, params string[] found) =>
        Assert.Equal(found, Hosts.In(text));

    [Theory]
    [InlineData("public sealed class BuyingRequest", "BuyingRequest")]
    [InlineData("var id = command.buyingRequestId;", "buyingRequestId")]
    [InlineData("private readonly IBuyingReader _reader;", "IBuyingReader")]
    [InlineData("bool openBuying, HasBUYINGFlag;", "openBuying", "HasBUYINGFlag")]
    [InlineData("int buying_id, id_buying, _buying;", "buying_id", "id_buying", "_buying")]
    [InlineData("SELECT * FROM BUYING.OPEN_BUYING_LINES", "BUYING", "OPEN_BUYING_LINES")]
    [InlineData("buying2 and 2buying and Buying2Go", "buying2", "2buying", "Buying2Go")]
    [InlineData("PeopleDeskClient, people_desk, PEOPLE_DESK_ID, IPeopleDesk", "PeopleDeskClient", "people_desk", "PEOPLE_DESK_ID", "IPeopleDesk")]
    public void A_name_is_found_as_a_part_of_an_identifier(string text, params string[] found) =>
        Assert.Equal(found, Hosts.In(text));

    [Theory]
    [InlineData("outbuying and overbuying")]
    [InlineData("Buyings, buyingly, Buyingness")]
    [InlineData("REBUYING BUYINGS")]
    [InlineData("a buy, the buyer, to buy in")]
    [InlineData("people and a desk: People, Desk, DeskOfPeople, people.desk")]
    [InlineData("PeopleDesktop, PeopleDesks, peopledesks")]
    [InlineData("Workflow.Cases.Read, workflow.tasks.v1, case.businessKey, ORDER BY DUE_AT")]
    [InlineData("")]
    public void A_longer_word_that_only_has_the_letters_of_a_name_is_not_found(string text) =>
        Assert.Empty(Hosts.In(text));

    [Fact]
    public void Every_business_service_of_the_platform_is_found_as_a_word_and_as_a_part_of_an_identifier()
    {
        var hosts = HostNames.OfThePlatform();

        // The folders are there, and each name is one the scan can find: a word of letters and digits.
        Assert.NotEmpty(hosts.Names);
        Assert.All(hosts.Names, name =>
        {
            Assert.Matches("^[A-Za-z][A-Za-z0-9]*$", name);
            Assert.Equal(new[] { name }, hosts.In($"// handed to {name} when the case ends"));
            Assert.Equal(new[] { name.ToLowerInvariant() }, hosts.In($"\"{name.ToLowerInvariant()}.things.v1\""));
            Assert.Equal(new[] { $"{name}Thing" }, hosts.In($"public sealed record {name}Thing(Guid Id);"));
            Assert.Equal(new[] { $"{name.ToUpperInvariant()}_ID" }, hosts.In($"WHERE {name.ToUpperInvariant()}_ID = :id"));
            Assert.Empty(hosts.In($"x{name.ToLowerInvariant()}y"));
        });
    }

    [Theory]
    [InlineData("src/Workflow.Api/Program.cs", true)]
    [InlineData("src/Workflow.Api/appsettings.json", true)]
    [InlineData("src/Workflow.Api/Properties/launchSettings.json", true)]
    [InlineData("tests/Workflow.Domain.Tests/CaseTests.cs", true)]
    [InlineData("tests/Workflow.TestSupport/ManualTime.cs", true)]
    [InlineData(@"tests\Workflow.IntegrationTests\Support\WorkflowTestHost.cs", true)]
    // Only a folder of that very name is left out: not a file, and not a folder whose name merely starts like it.
    [InlineData("src/Workflow.Domain/Definitions/Examples.cs", true)]
    [InlineData("src/Workflow.Domain/ExamplesOfUse/Sample.cs", true)]
    [InlineData("src/Workflow.Api/docs/integration.md", true)]
    [InlineData("src/Workflow.Contracts/Examples/purchase-approval.json", false)]
    [InlineData("tests/Definitions/Examples/deep/leave-request.json", false)]
    [InlineData("src/Workflow.Api/bin/Debug/net10.0/Workflow.Api.dll", false)]
    [InlineData("src/Workflow.Api/obj/project.assets.json", false)]
    [InlineData(@"tests\Workflow.IntegrationTests\obj\project.assets.json", false)]
    [InlineData("tests/Workflow.ArchitectureTests/LayerDependencyTests.cs", false)]
    [InlineData("README.md", false)]
    [InlineData("deploy/helm/values.yaml", false)]
    public void The_two_trees_are_read_but_for_examples_build_output_and_the_project_of_the_scan(string relativePath, bool scanned) =>
        Assert.Equal(scanned, HostNames.IsScanned(relativePath));

    [Fact]
    public void A_name_in_a_file_is_reported_with_its_file_its_line_and_its_word()
    {
        var service = Directory.CreateTempSubdirectory("workflow-host-names-");
        try
        {
            Write(service, "src/Workflow.Api/Program.cs", "var a = 1;\r\nvar client = new BuyingClient();\r\n");
            Write(service, "tests/Workflow.Domain.Tests/CaseTests.cs", "// nothing here\n\n// buying, then people\n");
            Write(service, "src/Workflow.Api/appsettings.json", "{ \"Clients\": {} }");
            // Left out: a worked example, build output, the project of the scan, and what is outside the two trees.
            Write(service, "src/Workflow.Contracts/Examples/purchase-approval.json", "{ \"owner\": \"buying\" }");
            Write(service, "src/Workflow.Api/bin/net10.0/notes.txt", "buying");
            Write(service, "tests/Workflow.Domain.Tests/obj/notes.txt", "buying");
            Write(service, "tests/Workflow.ArchitectureTests/LayerDependencyTests.cs", "\"Buying.\"");
            Write(service, "README.md", "Buying");
            // Not a text file.
            Write(service, "src/Workflow.Api/logo.png", "buying\0\u0001\u0002");

            var found = Hosts.InFilesOf(service.FullName);

            Assert.Equal(
                new[] { "src/Workflow.Api/Program.cs(2): BuyingClient", "tests/Workflow.Domain.Tests/CaseTests.cs(3): buying" },
                found);
        }
        finally
        {
            service.Delete(recursive: true);
        }
    }

    private static void Write(DirectoryInfo service, string relativePath, string text)
    {
        var file = Path.Combine(service.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
