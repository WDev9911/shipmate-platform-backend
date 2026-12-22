namespace ShipMate.Application.Exceptions;

public class WorkspaceArchivedException : AppException
{
    public override string ErrorCode => "WORKSPACE_ARCHIVED";
    public override int StatusCode => 409;

    public WorkspaceArchivedException()
        : base("This workspace is archived, so it can only be read.")
    {
    }
}
