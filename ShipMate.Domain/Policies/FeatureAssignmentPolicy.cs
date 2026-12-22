using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShipMate.Domain.Enums;

namespace ShipMate.Domain.Policies;

/// <summary>LOCK Feature Assignment: who may take a feature, and the branch name they get.</summary>
public static partial class FeatureAssignmentPolicy
{
    private const int MaximumNameLength = 40;
    private const string FallbackName = "tinh-nang";

    // A developer is qualified when their declared skill reaches the feature's complexity.
    public static bool IsQualified(int? skillLevel, int complexity) => skillLevel >= complexity;

    /// <summary>
    /// feature/{fe or be}-{name}-{first 8 of the feature id}-{username}: the side and the name let a person tell what the
    /// branch is for, and the id keeps it apart from a branch left in the repository by an earlier workspace with a feature
    /// of the same name. A feature without a layer gets no side: every feature DEFINE makes now, and those locked before
    /// features had one.
    /// </summary>
    public static string BranchNameFor(Guid featureId, string featureName, string githubUsername, FeatureLayer? layer = null)
    {
        var side = layer switch
        {
            FeatureLayer.Frontend => "fe-",
            FeatureLayer.Backend => "be-",
            _ => string.Empty
        };

        return $"feature/{side}{Slug(featureName)}-{featureId.ToString()[..8]}-{githubUsername}";
    }

    // "Huỷ lịch đã đặt" becomes "huy-lich-da-dat": no accents, only letters and digits, cut at a word end.
    private static string Slug(string name)
    {
        var plain = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c));
            }
        }

        var slug = NotLetterOrDigit().Replace(plain.ToString(), "-").Trim('-');
        if (slug.Length > MaximumNameLength)
        {
            var cut = slug[..MaximumNameLength];
            var lastDash = cut.LastIndexOf('-');
            slug = (lastDash > 0 ? cut[..lastDash] : cut).Trim('-');
        }

        return slug.Length == 0 ? FallbackName : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotLetterOrDigit();
}
