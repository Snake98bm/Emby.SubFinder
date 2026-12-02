using Xunit;

namespace Emby.SubFinder.Tests;

/// <summary>1.0.5: run logs are kept by days (30 by default), the newest 30 always.</summary>
public class RunLogDaysTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sf-logdays-" + Guid.NewGuid().ToString("N"));

    public RunLogDaysTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Run_logs_are_kept_by_days_with_the_newest_30_always_kept_and_other_logs_left_alone()
    {
        var now = DateTime.UtcNow;
        for (var i = 0; i < 40; i++)
        {
            var f = Path.Combine(_dir, $"subfinder-20260101-0000{i:00}.txt");
            File.WriteAllText(f, "old");
            File.SetLastWriteTimeUtc(f, now.AddDays(-79 + i));
        }
        for (var i = 0; i < 10; i++) File.WriteAllText(Path.Combine(_dir, $"subfinder-20261202-0000{i:00}.txt"), "new");
        File.WriteAllText(Path.Combine(_dir, "subfinder-successes.log"), "not a run log");

        RunLog.DeleteOldFiles(_dir, "subfinder", 30, 30, 2000, now);
        Assert.Equal(30, Directory.GetFiles(_dir, "subfinder-*.txt").Length);

        RunLog.DeleteOldFiles(_dir, "subfinder", 5, 30, 2000, now);
        Assert.Equal(10, Directory.GetFiles(_dir, "subfinder-*.txt").Length);

        RunLog.DeleteOldFiles(_dir, "subfinder", 5, 30, 4, now);
        Assert.Equal(4, Directory.GetFiles(_dir, "subfinder-*.txt").Length);
        Assert.True(File.Exists(Path.Combine(_dir, "subfinder-successes.log")));
    }
}
