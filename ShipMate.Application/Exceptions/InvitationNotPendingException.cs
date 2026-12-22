namespace ShipMate.Application.Exceptions;

public class InvitationNotPendingException : AppException
{
    public override string ErrorCode => "INVITATION_NOT_PENDING";
    public override int StatusCode => 409;

    public InvitationNotPendingException()
        : base("This invitation was already accepted, declined or cancelled.")
    {
    }
}
