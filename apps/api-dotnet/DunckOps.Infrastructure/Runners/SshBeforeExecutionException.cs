namespace DunckOps.Infrastructure.Runners;

// No remote command has been dispatched when this exception is raised.
internal sealed class SshBeforeExecutionException(Exception innerException)
    : Exception("SSH connection failed before command dispatch.", innerException);
