using ShipMate.Domain.Policies;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Tests.Domain;

public class MaintenanceChangePolicyTests
{
    private static ChangedFile Code(string patch) => new("src/app.ts", "modified", patch);

    private static bool Skips(string message, params ChangedFile[] files) =>
        MaintenanceChangePolicy.IsMaintenanceOnly([message], files, MaintenanceChangePolicy.DefaultPatterns);

    [Fact]
    public void MaintenanceMessage_WithOnlyCommentChanges_IsMaintenance() =>
        Assert.True(Skips("refactor: tidy comments", Code("@@ -1,2 +1,2 @@\n-// old note\n+// new note")));

    [Fact]
    public void MaintenanceMessage_WithReindentedCode_IsMaintenance() =>
        Assert.True(Skips("format code", Code("@@ -1,2 +1,2 @@\n-function a(){return 1;}\n+function a() {\n+    return 1;\n+}")));

    [Fact]
    public void MaintenanceMessage_WithANewLineOfLogic_StillNeedsTheAi() =>
        Assert.False(Skips("refactor: cleanup", Code("@@ -1 +1,2 @@\n x = 1;\n+chargeCustomer(order);")));

    [Fact]
    public void MaintenanceMessage_WithAChangedToken_StillNeedsTheAi() =>
        Assert.False(Skips("fix typo", Code("@@ -1 +1 @@\n-const limit = 10;\n+const limit = 1000;")));

    [Fact]
    public void LogicMessage_NeverSkips_EvenForCommentOnlyChanges() =>
        Assert.False(Skips("add payment flow", Code("@@ -1 +1 @@\n-// a\n+// b")));

    [Fact]
    public void OnlyDocsAndConfigFiles_AreMaintenanceWithAMaintenanceMessage() =>
        Assert.True(Skips("bump version",
            new ChangedFile("README.md", "modified", "@@ -1 +1 @@\n-v1\n+v2"),
            new ChangedFile(".gitignore", "modified", "@@ -1 +1 @@\n+bin/"),
            new ChangedFile("LICENSE", "modified", null),
            new ChangedFile("docs/guide/setup.md", "added", "@@ -0,0 +1 @@\n+hello")));

    [Fact]
    public void ASourceFileWithoutAPatch_IsNeverSkipped() =>
        Assert.False(Skips("refactor", new ChangedFile("src/big.ts", "modified", null)));

    [Fact]
    public void OneLogicFileAmongDocs_NeedsTheAi() =>
        Assert.False(Skips("refactor",
            new ChangedFile("README.md", "modified", "@@ -1 +1 @@\n-a\n+b"),
            Code("@@ -1 +1 @@\n-run();\n+runDifferently();")));

    [Fact]
    public void EveryCommitMustLookLikeMaintenance() =>
        Assert.False(MaintenanceChangePolicy.IsMaintenanceOnly(
            ["refactor: tidy", "add export feature"], [Code("@@ -1 +1 @@\n-// a\n+// b")], MaintenanceChangePolicy.DefaultPatterns));

    [Fact]
    public void NoCommits_NeverSkips() =>
        Assert.False(MaintenanceChangePolicy.IsMaintenanceOnly([], [Code("@@ -1 +1 @@\n-// a\n+// b")], MaintenanceChangePolicy.DefaultPatterns));

    [Theory]
    [InlineData("#include <stdio.h>")]
    [InlineData("*ptr = 0;")]
    [InlineData("--counter;")]
    public void LinesThatLookLikeCommentMarksButAreCode_AreNotComments(string line) =>
        Assert.False(Skips("refactor", Code($"@@ -0,0 +1 @@\n+{line}")));

    [Theory]
    [InlineData("# a note")]
    [InlineData("/* block */")]
    [InlineData("<!-- note -->")]
    [InlineData("-- sql note")]
    public void RealCommentLines_AreIgnored(string line) =>
        Assert.True(Skips("refactor", Code($"@@ -0,0 +1 @@\n+{line}")));

    [Theory]
    [InlineData("/* x */ Evil();")]
    [InlineData("*/ Evil();")]
    [InlineData("/* a */ b(); /* c */")]
    [InlineData("<!-- x --><script>evil()</script>")]
    public void CodeNextToABlockCommentMark_IsStillCode(string line) =>
        Assert.False(Skips("refactor", Code($"@@ -0,0 +1 @@\n+{line}")));

    [Theory]
    [InlineData("/*")]
    [InlineData("*/")]
    [InlineData("/** doc */")]
    [InlineData("<!--")]
    [InlineData("-->")]
    public void BlockCommentOpenersAndClosersAlone_AreComments(string line) =>
        Assert.True(Skips("refactor", Code($"@@ -0,0 +1 @@\n+{line}")));

    [Theory]
    [InlineData("README.exe")]
    [InlineData("README.cs")]
    [InlineData("LICENSE.js")]
    [InlineData("docs/build.js")]
    [InlineData("docs/Makefile")]
    public void ARunnableFileWithADocName_IsNotADocFile(string path) =>
        Assert.False(Skips("refactor", new ChangedFile(path, "modified", null)));

    [Theory]
    [InlineData("README")]
    [InlineData("readme.txt")]
    [InlineData("LICENSE-MIT.md")]
    [InlineData("docs/diagram.png")]
    public void PlainDocFiles_StillCount(string path) =>
        Assert.True(Skips("refactor", new ChangedFile(path, "modified", null)));

    // ---- the patterns come from the platform settings ----

    private static readonly ChangedFile OnlyAComment = Code("@@ -1 +1 @@\n-// a\n+// b");

    [Fact]
    public void ACustomPattern_IsWhatCounts_NotTheDefaultWords()
    {
        Assert.True(MaintenanceChangePolicy.IsMaintenanceOnly(["chore: tidy"], [OnlyAComment], ["chore"]));
        Assert.False(MaintenanceChangePolicy.IsMaintenanceOnly(["refactor: tidy"], [OnlyAComment], ["chore"]));
    }

    [Fact]
    public void NoPatterns_NeverSkips() =>
        Assert.False(MaintenanceChangePolicy.IsMaintenanceOnly(["refactor: tidy"], [OnlyAComment], []));

    [Fact]
    public void AMessageMatchesAnyOfThePatterns_InAnyCase() =>
        Assert.True(MaintenanceChangePolicy.IsMaintenanceOnly(["DOCS: update"], [OnlyAComment], ["chore", "docs"]));

    [Fact]
    public void APatternMatchesInsideWords_SoAShortOneMatchesMore() =>
        Assert.True(MaintenanceChangePolicy.IsMaintenanceOnly(["prefix the names"], [OnlyAComment], ["fix"]));

    [Fact]
    public void TheDefaultPatterns_AreTheFourThatWereBuiltIn() =>
        Assert.Equal(["fix typo", "refactor", "bump version", "format code"], MaintenanceChangePolicy.DefaultPatterns);

    [Fact]
    public void AMatchingMessageStillNeedsHarmlessFiles() =>
        Assert.False(MaintenanceChangePolicy.IsMaintenanceOnly(
            ["chore: tidy"], [Code("@@ -1 +1 @@\n-run();\n+runDifferently();")], ["chore"]));
}
