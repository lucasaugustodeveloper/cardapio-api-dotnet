namespace Cardapio.Api.Configuration;

public sealed class ApiConfigurationException(string settingName)
    : InvalidOperationException($"Invalid configuration for '{settingName}'.");
