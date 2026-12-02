namespace Cardapio.Api.Http;

public sealed class ApiException(int statusCode, string message, string? code = null) : Exception(message)
{
    public int StatusCode { get; } = statusCode is >= 400 and <= 499
        ? statusCode
        : throw new ArgumentOutOfRangeException(nameof(statusCode));

    public string? Code { get; } = string.IsNullOrWhiteSpace(code) ? null : code;
}
