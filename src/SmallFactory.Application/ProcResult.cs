namespace SmallFactory.Application;

public enum ProcStatus { Exited, NotStarted, TimedOut, Cancelled }

public sealed record ProcResult(ProcStatus Status, int ExitCode, string Stdout, string Stderr, string Combined, string? Error);
