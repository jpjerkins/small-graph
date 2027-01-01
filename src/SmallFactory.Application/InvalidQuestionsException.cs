namespace SmallFactory.Application;

public sealed class InvalidQuestionsException(string message) : Exception(message);
