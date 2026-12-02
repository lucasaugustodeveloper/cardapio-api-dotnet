namespace Cardapio.Application.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
