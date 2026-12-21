namespace BarretApi.Core.Models;

public sealed class PlatformAuthenticationException(string message) : InvalidOperationException(message);
