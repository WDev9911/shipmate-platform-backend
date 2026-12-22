using ShipMate.Application.DTOs.Verify;
using ShipMate.Application.Validators.Verify;

namespace ShipMate.Tests.Application;

public class VerifyRequestValidatorTests
{
    private readonly SetVerificationItemApplicabilityRequestValidator _applicability = new();
    private readonly CheckVerificationItemRequestValidator _check = new();

    [Fact]
    public void NotApplicable_WithoutAReason_IsInvalid()
    {
        var result = _applicability.Validate(new SetVerificationItemApplicabilityRequest { Applicable = false });

        Assert.False(result.IsValid);
    }

    [Fact]
    public void NotApplicable_WithAShortReason_IsInvalid()
    {
        var result = _applicability.Validate(new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "no" });

        Assert.False(result.IsValid);
    }

    [Fact]
    public void NotApplicable_WithAReasonOfTenCharacters_IsValid()
    {
        var result = _applicability.Validate(
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = new string('x', 10) });

        Assert.True(result.IsValid);
    }

    [Fact]
    public void NotApplicable_WithAReasonLongerThan500_IsInvalid()
    {
        var result = _applicability.Validate(
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = new string('x', 501) });

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Applicable_WithoutAReason_IsValid()
    {
        var result = _applicability.Validate(new SetVerificationItemApplicabilityRequest { Applicable = true });

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Note_OfExactly500_IsValid_AndLongerIsNot()
    {
        Assert.True(_check.Validate(new CheckVerificationItemRequest { Checked = true, Note = new string('x', 500) }).IsValid);
        Assert.False(_check.Validate(new CheckVerificationItemRequest { Checked = true, Note = new string('x', 501) }).IsValid);
    }

    [Fact]
    public void NoNote_IsValid()
    {
        Assert.True(_check.Validate(new CheckVerificationItemRequest { Checked = false }).IsValid);
    }
    // ---- "not working" reports (BE-5): 10 to 500 characters, counted without the spaces around ----

    [Theory]
    [InlineData("Booking shows an error", true)]
    [InlineData("  too short  ", false)]
    [InlineData("", false)]
    public void ReportNeedsFix_NeedsANoteOf10To500Characters(string note, bool valid)
    {
        Assert.Equal(valid, new ReportNeedsFixRequestValidator().Validate(new ReportNeedsFixRequest { Note = note }).IsValid);
        Assert.False(new ReportNeedsFixRequestValidator().Validate(new ReportNeedsFixRequest { Note = new string('x', 501) }).IsValid);
    }

    [Theory]
    [InlineData("It works on the live site", true)]
    [InlineData("   no   ", false)]
    public void DismissNeedsFix_NeedsAReasonOf10To500Characters(string reason, bool valid)
    {
        Assert.Equal(valid, new DismissNeedsFixRequestValidator().Validate(new DismissNeedsFixRequest { Reason = reason }).IsValid);
        Assert.True(new DismissNeedsFixRequestValidator().Validate(new DismissNeedsFixRequest { Reason = new string('x', 500) }).IsValid);
    }
}
