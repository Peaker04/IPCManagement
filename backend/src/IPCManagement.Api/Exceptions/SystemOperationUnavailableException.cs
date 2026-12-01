namespace IPCManagement.Api.Exceptions;

public sealed class SystemOperationUnavailableException(string message) : InvalidOperationException(message);
