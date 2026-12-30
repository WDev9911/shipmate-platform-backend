using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Validators.Build;

namespace ShipMate.Tests.Application;

public class BuildSubmissionQueryValidatorTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 50, true)]
    [InlineData(1, 51, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 20, false)]
    [InlineData(1_000_001, 20, false)]
    public void OnlyAReasonablePageIsAccepted(int page, int pageSize, bool valid)
    {
        var result = new BuildSubmissionQueryValidator().Validate(new BuildSubmissionQuery { Page = page, PageSize = pageSize });

        Assert.Equal(valid, result.IsValid);
    }
}
