namespace ShipMate.Application.Exceptions;

public class VerificationItemUnknownException : AppException
{
    public override string ErrorCode => "VERIFY_ITEM_UNKNOWN";
    public override int StatusCode => 400;

    public VerificationItemUnknownException()
        : base("That is not one of the checks of the Verification Checklist.")
    {
    }
}

public class VerificationItemNotApplicableException : AppException
{
    public override string ErrorCode => "VERIFY_ITEM_NOT_APPLICABLE";
    public override int StatusCode => 409;

    public VerificationItemNotApplicableException()
        : base("This check was marked as not applicable. Mark it applicable again before ticking it.")
    {
    }
}

public class VerificationMainJourneyRequiredException : AppException
{
    public override string ErrorCode => "VERIFY_MAIN_JOURNEY_REQUIRED";
    public override int StatusCode => 409;

    public VerificationMainJourneyRequiredException()
        : base("The main user journey can't be skipped: every product has one.")
    {
    }
}

public class VerificationChecklistConflictException : AppException
{
    public override string ErrorCode => "VERIFY_CHECKLIST_CONFLICT";
    public override int StatusCode => 409;

    public VerificationChecklistConflictException()
        : base("Someone else changed this checklist at the same time. Reload it and try again.")
    {
    }
}

public class VerificationFeatureUnknownException : AppException
{
    public override string ErrorCode => "VERIFY_FEATURE_UNKNOWN";
    public override int StatusCode => 400;

    public VerificationFeatureUnknownException()
        : base("That feature is not on this Verification Checklist.")
    {
    }
}

public class VerificationFeatureNotApprovedException : AppException
{
    public override string ErrorCode => "VERIFY_FEATURE_NOT_APPROVED";
    public override int StatusCode => 409;

    public VerificationFeatureNotApprovedException()
        : base("This feature's newest submission is not approved yet. Approve it in BUILD before verifying it.")
    {
    }
}

public class VerificationFeatureNotMergedException : AppException
{
    public override string ErrorCode => "VERIFY_FEATURE_NOT_MERGED";
    public override int StatusCode => 409;

    public VerificationFeatureNotMergedException()
        : base("The approved code of this feature is not in the default branch yet. Merge it before verifying it.")
    {
    }
}

public class VerificationNoteRequiredException : AppException
{
    public override string ErrorCode => "VERIFY_NOTE_REQUIRED";
    public override int StatusCode => 400;

    public VerificationNoteRequiredException()
        : base("Say what you tried on the running product (10 to 500 characters).")
    {
    }
}

public class VerificationItemHasFeaturesException : AppException
{
    public override string ErrorCode => "VERIFY_ITEM_HAS_FEATURES";
    public override int StatusCode => 409;

    public VerificationItemHasFeaturesException()
        : base("This check has features listed under it: confirm them instead, or move them to another check first.")
    {
    }
}

public class VerificationTargetNotApplicableException : AppException
{
    public override string ErrorCode => "VERIFY_TARGET_NOT_APPLICABLE";
    public override int StatusCode => 409;

    public VerificationTargetNotApplicableException()
        : base("That check was marked as not applicable. Mark it applicable again before moving a feature to it.")
    {
    }
}

public class VerificationFeaturesNotVerifiedException : AppException
{
    public override string ErrorCode => "VERIFY_FEATURES_NOT_VERIFIED";
    public override int StatusCode => 409;

    public VerificationFeaturesNotVerifiedException()
        : base("Confirm every feature first: this check is made on the finished product.")
    {
    }
}

public class VerificationVersionShippedException : AppException
{
    public override string ErrorCode => "VERIFY_VERSION_SHIPPED";
    public override int StatusCode => 409;

    public VerificationVersionShippedException()
        : base("This version is already shipped, so its checklist can't be changed.")
    {
    }
}

public class VerificationVersionNotLatestException : AppException
{
    public override string ErrorCode => "VERIFY_VERSION_NOT_LATEST";
    public override int StatusCode => 409;

    public VerificationVersionNotLatestException()
        : base("A newer version replaced this one. Verify the newest version.")
    {
    }
}

public class VerificationNeedsFixActiveException : AppException
{
    public override string ErrorCode => "VERIFY_NEEDS_FIX_ACTIVE";
    public override int StatusCode => 409;

    public VerificationNeedsFixActiveException()
        : base("This feature was reported as not working. It can be confirmed again once the report is withdrawn or dismissed, or a fix is approved.")
    {
    }
}

public class VerificationNeedsFixNotReporterException : AppException
{
    public override string ErrorCode => "VERIFY_NEEDS_FIX_NOT_REPORTER";
    public override int StatusCode => 403;

    public VerificationNeedsFixNotReporterException()
        : base("Only the member who reported it can withdraw this report. A Manager can dismiss it.")
    {
    }
}
