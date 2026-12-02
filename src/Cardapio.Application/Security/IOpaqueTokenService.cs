namespace Cardapio.Application.Security;

public interface IOpaqueTokenService
{
    string Generate();

    string Hash(string token);

    bool Matches(string token, string? storedHash);
}
