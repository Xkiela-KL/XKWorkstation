using XKWorkstation.Services.Codex;

namespace XKWorkstation.Tests;

public class WorkerInventoryTests {
    [Fact]
    public void MetadataDoesNotClaimLiveWorkerOrRegisteredProject() {
        var input = new MetadataSnapshot { Ok = true, Threads = [new() { Id = "same", Name = "Task", Cwd = @"D:\Repo\Project", UpdatedAt = 1792840000 }] };
        var windows = Assert.Single(WorkerInventory.MetadataRows(input, "Windows", false));
        var pi = Assert.Single(WorkerInventory.MetadataRows(input, "Raspberry Pi", true));
        Assert.NotEqual(windows.Id, pi.Id);
        Assert.Equal("Codex", windows.Provider);
        Assert.Contains("Live-Status unbekannt", windows.State);
        Assert.Null(windows.RegisteredProjectId);
        Assert.Equal("Project", windows.Project);
        Assert.True(pi.Stale);
        Assert.False(windows.Stale);
    }
    [Theory]
    [InlineData("/home/xkiela/work/demo/", "demo")]
    [InlineData("C:\\Repo\\Game\\", "Game")]
    [InlineData("", "Ohne Projektordner")]
    public void CrossPlatformWorkspaceNames(string path, string expected) => Assert.Equal(expected, WorkerInventory.WorkspaceName(path));
    [Fact]
    public void MalformedTimestampDoesNotBreakInventory() {
        var input = new MetadataSnapshot { Threads = [new() { Id = "thread", UpdatedAt = long.MaxValue }] };
        Assert.Null(Assert.Single(WorkerInventory.MetadataRows(input, "Windows", false)).LastActivity);
    }
}
