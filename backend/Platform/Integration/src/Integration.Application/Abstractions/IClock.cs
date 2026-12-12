namespace Integration.Application.Abstractions;

public interface IClock
{
    DateTime UtcNow { get; }
}
