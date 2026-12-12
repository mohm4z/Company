using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace Integration.Connectors.MockPartner;

/// <summary>Settings of a mock partner connection (secrets are separate: <c>ApiKey</c>).</summary>
[Description("Mock partner connection settings.")]
public sealed record MockPartnerSettings
{
    [Required]
    [Url]
    [StringLength(300)]
    [Description("Base address of the mock partner, e.g. http://localhost:5099.")]
    public required string BaseUrl { get; init; }
}
