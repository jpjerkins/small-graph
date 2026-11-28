namespace SmallFactory.Capacity;

public abstract record Reading(DateTimeOffset Taken);
public sealed record Usage(double FiveHour, double SevenDay, DateTimeOffset SevenDayResets, DateTimeOffset Taken) : Reading(Taken);
public sealed record Balance(double Dollars, DateTimeOffset Taken) : Reading(Taken);
public sealed class UnreadableException(string message) : Exception(message);
