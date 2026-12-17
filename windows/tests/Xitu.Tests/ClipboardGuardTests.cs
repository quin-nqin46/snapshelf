using Xunit;

namespace Clothesline.Tests;

public sealed class ClipboardGuardTests : IDisposable
{
    public ClipboardGuardTests()
    {
        ClipboardGuard.Reset();
    }

    public void Dispose()
    {
        ClipboardGuard.Reset();
    }

    [Fact]
    public void RunOwnWrite_SuppressesOwnUpdateOnce()
    {
        uint sequence = 10;
        ClipboardGuard.SequenceNumberProvider = () => sequence;

        var wrote = false;
        ClipboardGuard.RunOwnWrite(() =>
        {
            wrote = true;
            sequence = 11;
        });

        Assert.True(wrote);
        Assert.True(ClipboardGuard.ConsumeIfOwnUpdate());
        Assert.False(ClipboardGuard.ConsumeIfOwnUpdate());
    }

    [Fact]
    public void RunOwnWrite_HandlesSynchronousUpdateDuringWrite()
    {
        uint sequence = 20;
        ClipboardGuard.SequenceNumberProvider = () => sequence;

        var consumedDuringWrite = false;
        ClipboardGuard.RunOwnWrite(() =>
        {
            sequence = 21;
            consumedDuringWrite = ClipboardGuard.ConsumeIfOwnUpdate();
        });

        Assert.True(consumedDuringWrite);
        // Same sequence recorded by IgnoreCurrentSequence can still be suppressed once,
        // while a new user screenshot with a higher sequence must not be ignored.
        sequence = 22;
        Assert.False(ClipboardGuard.ConsumeIfOwnUpdate());
    }

    [Fact]
    public void RunOwnWrite_RecordsSequenceAfterSynchronousConsume()
    {
        uint sequence = 30;
        ClipboardGuard.SequenceNumberProvider = () => sequence;

        ClipboardGuard.RunOwnWrite(() =>
        {
            sequence = 31;
            Assert.True(ClipboardGuard.ConsumeIfOwnUpdate());
        });

        // A delayed duplicate notification with the same sequence is ignored once.
        Assert.True(ClipboardGuard.ConsumeIfOwnUpdate());
        Assert.False(ClipboardGuard.ConsumeIfOwnUpdate());
    }

    [Fact]
    public void RunOwnWrite_CancelsAndRethrowsWhenWriteThrows()
    {
        uint sequence = 40;
        ClipboardGuard.SequenceNumberProvider = () => sequence;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ClipboardGuard.RunOwnWrite(() => throw new InvalidOperationException("clipboard busy")));

        Assert.Equal("clipboard busy", ex.Message);
        Assert.False(ClipboardGuard.ConsumeIfOwnUpdate());
    }

    [Fact]
    public void RunOwnWrite_ThrowsOnNullActionWithoutArming()
    {
        ClipboardGuard.SequenceNumberProvider = () => 50;

        Assert.Throws<ArgumentNullException>(() => ClipboardGuard.RunOwnWrite(null!));
        Assert.False(ClipboardGuard.ConsumeIfOwnUpdate());
    }
}
