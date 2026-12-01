using Emby.SubFinder.Core;

using Xunit;

namespace Emby.SubFinder.Tests;

/// <summary>The "Still need subtitles" number above the tabs: made in the background, kept a while, counted again after a change.</summary>
public class CountTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    [Fact]
    public void FirstLookStartsACountAndShowsCounting()
    {
        var calls = 0;
        var count = new BackgroundCount(_ => { calls++; return 42; });
        var first = count.Get(T0, MaxAge, mayStart: true);
        Assert.True(first.Counting);
        Assert.Null(first.Value);
        count.Wait();
        var second = count.Get(T0.AddMinutes(1), MaxAge, mayStart: true);
        Assert.False(second.Counting);
        Assert.Equal(42, second.Value);
        Assert.NotNull(second.CountedUtc);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void KeptUntilTooOldThenCountedAgain()
    {
        var calls = 0;
        var count = new BackgroundCount(_ => ++calls);
        count.Get(T0, MaxAge, true);
        count.Wait();
        Assert.False(count.Get(T0.AddMinutes(29), MaxAge, true).Counting);
        Assert.True(count.Get(T0.AddMinutes(31), MaxAge, true).Counting);
        count.Wait();
        Assert.Equal(2, count.Get(T0.AddMinutes(32), MaxAge, true).Value);
    }

    [Fact]
    public void AChangeAfterTheCountMakesItCountAgain()
    {
        var calls = 0;
        var count = new BackgroundCount(_ => ++calls);
        count.Get(T0, MaxAge, true);
        count.Wait();
        count.Changed(T0.AddSeconds(-5));   // a run that ended before the count: nothing new
        Assert.False(count.Get(T0.AddMinutes(1), MaxAge, true).Counting);
        count.Changed(T0.AddMinutes(2));    // settings saved, or a run ended, after it
        Assert.True(count.Get(T0.AddMinutes(3), MaxAge, true).Counting);
        count.Wait();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void NotStartedWhileARunIsGoingButTheLastNumberStays()
    {
        var count = new BackgroundCount(_ => 7);
        Assert.False(count.Get(T0, MaxAge, mayStart: false).Counting);
        count.Get(T0, MaxAge, true);
        count.Wait();
        count.Changed(T0.AddMinutes(1));
        var during = count.Get(T0.AddMinutes(2), MaxAge, mayStart: false);
        Assert.False(during.Counting);
        Assert.Equal(7, during.Value);
    }

    [Fact]
    public void AFailedCountSaysWhyAndKeepsTheLastNumber()
    {
        var fail = false;
        var count = new BackgroundCount(_ => fail ? throw new IOException("share is off") : 5);
        count.Get(T0, MaxAge, true);
        count.Wait();
        fail = true;
        count.Get(T0.AddHours(1), MaxAge, true);
        count.Wait();
        var after = count.Get(T0.AddHours(1).AddMinutes(1), MaxAge, true);
        Assert.Equal(5, after.Value);
        Assert.Equal("share is off", after.Problem);
        Assert.False(after.Counting);   // not tried again on every look
    }

    [Fact]
    public void NothingToCountIsNull()
    {
        var count = new BackgroundCount(_ => null);
        count.Get(T0, MaxAge, true);
        count.Wait();
        var s = count.Get(T0.AddMinutes(1), MaxAge, true);
        Assert.Null(s.Value);
        Assert.NotNull(s.CountedUtc);
    }
}
