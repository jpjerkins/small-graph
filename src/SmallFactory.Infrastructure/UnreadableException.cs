namespace SmallFactory.Infrastructure;

public sealed class UnreadableException(string message) : Exception(message);
