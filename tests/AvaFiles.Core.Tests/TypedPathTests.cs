using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class TypedPathTests
{
    [Fact]
    public void ExpandsVariablesHomeShellFoldersAndQuotesAsExplorerDoes()
    {
        string home = Path.Combine(Path.GetTempPath(), "ava-home");
        string root = Path.Combine(Path.GetTempPath(), "ava typed");
        Environment.SetEnvironmentVariable("AVA_TYPED_ROOT", root);
        try
        {
            Assert.Equal(Path.Combine(root, "Programs"), TypedPath.Expand(Path.Combine("%AVA_TYPED_ROOT%", "Programs"), home));
            // Windows variable names ignore case, as in File Explorer.
            if (OperatingSystem.IsWindows())
                Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), TypedPath.Expand("%localappdata%", home));
            Assert.Equal(root, TypedPath.Expand("  \"%AVA_TYPED_ROOT%\"  ", home));
            Assert.Equal(home, TypedPath.Expand("~", home));
            Assert.Equal(Path.Combine(home, "src"), TypedPath.Expand("~/src", home));
            Assert.Equal(Path.Combine(home, "src"), TypedPath.Expand("~//src", home));
            Assert.Equal(Path.Combine(home, "Downloads", "setup"), TypedPath.Expand("shell:Downloads//setup", home));
            string moved = Path.Combine(root, "Moved downloads");
            Assert.Equal(Path.Combine(moved, "setup"), TypedPath.Expand("shell:Downloads/setup", home, moved));
            // Member names in a ZIP address are literal, even one that looks like a variable.
            Assert.Equal("zip:C:/a.zip!/%AVA_TYPED_ROOT%", TypedPath.Expand("zip:C:/a.zip!/%AVA_TYPED_ROOT%", home));
            Assert.Equal(Path.Combine(home, "Downloads", "setup"), TypedPath.Expand("shell:Downloads/setup", home));
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), TypedPath.Expand("shell:AppData", home));
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), TypedPath.Expand("shell:Local AppData", home));
            // Unknown names stay as typed, so the folder load reports them.
            Assert.Equal("%AVA_TYPED_MISSING%", TypedPath.Expand("%AVA_TYPED_MISSING%", home));
            Assert.Equal("shell:NoSuchFolder", TypedPath.Expand("shell:NoSuchFolder", home));
            Assert.Equal("100% done", TypedPath.Expand("100% done", home));
        }
        finally { Environment.SetEnvironmentVariable("AVA_TYPED_ROOT", null); }
    }
}
