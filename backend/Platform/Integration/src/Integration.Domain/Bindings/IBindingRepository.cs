namespace Integration.Domain.Bindings;

public interface IBindingRepository
{
    Task<Binding?> GetAsync(string capabilityId, CancellationToken cancellationToken);

    void Add(Binding binding);
}
