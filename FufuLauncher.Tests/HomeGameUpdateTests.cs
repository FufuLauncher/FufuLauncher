using FufuLauncher.Services.GameServer;
using FufuLauncher.ViewModels;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class HomeGameUpdateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LaunchAndPredownloadCanOverlapInEitherOrder(bool predownloadFirst)
    {
        var gates = new GameDirectoryLock();
        string path = Path.Combine(Path.GetTempPath(), "game");
        var firstAccess = predownloadFirst ? GameDirectoryAccess.ChunkCache : GameDirectoryAccess.GameFiles;
        var secondAccess = predownloadFirst ? GameDirectoryAccess.GameFiles : GameDirectoryAccess.ChunkCache;

        using var first = gates.TryAcquire(path, firstAccess);
        using var second = gates.TryAcquire(path, secondAccess);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(gates.TryAcquire(path, GameDirectoryAccess.All));
        Assert.Null(gates.TryAcquire(path, firstAccess));

        first.Dispose();
        using var replacement = gates.TryAcquire(path, firstAccess);
        Assert.NotNull(replacement);
        first.Dispose();
        Assert.Null(gates.TryAcquire(path, firstAccess));

        replacement.Dispose();
        Assert.Null(gates.TryAcquire(path, GameDirectoryAccess.All));
        second.Dispose();
        using var update = gates.TryAcquire(path, GameDirectoryAccess.All);
        Assert.NotNull(update);
    }

    [Fact]
    public void UpdateBlocksBothResourcesOnlyForTheSameInstallation()
    {
        var gates = new GameDirectoryLock();
        string path = Path.Combine(Path.GetTempPath(), "game");
        using var update = gates.TryAcquire(path, GameDirectoryAccess.All);
        Assert.NotNull(update);
        Assert.Null(gates.TryAcquire(Path.Combine(path, "."), GameDirectoryAccess.GameFiles));
        Assert.Null(gates.TryAcquire(path + Path.DirectorySeparatorChar, GameDirectoryAccess.ChunkCache));
        using var other = gates.TryAcquire(path + "-other", GameDirectoryAccess.All);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task MissingChunkRestoresTheSameOfferAfterACompletedPredownload()
    {
        string chunk = Path.GetTempFileName();
        try
        {
            var target = new Version(3, 0);
            var offer = new HomePredownloadOffer(target, () => Task.FromResult(File.Exists(chunk)));
            await offer.RefreshCacheAsync();
            Assert.False(offer.NeedsDownload);
            File.Delete(chunk);
            await offer.RefreshCacheAsync();
            Assert.True(offer.NeedsDownload);

            File.WriteAllText(chunk, "downloaded");
            offer.MarkComplete();
            Assert.False(offer.NeedsDownload);
            await offer.RefreshCacheAsync();
            Assert.False(offer.NeedsDownload);
            File.Delete(chunk);
            await offer.RefreshCacheAsync();
            Assert.Equal(target, offer.Target);
            Assert.True(offer.NeedsDownload);
        }
        finally
        {
            File.Delete(chunk);
        }
    }

    [Fact]
    public async Task CompletionInvalidatesAnOlderCacheScan()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var offer = new HomePredownloadOffer(new Version(3, 0), () =>
        {
            started.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return Task.FromResult(false);
        });
        var scan = offer.RefreshCacheAsync();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            offer.MarkComplete();
        }
        finally
        {
            resume.Set();
            await scan;
        }
        Assert.False(offer.NeedsDownload);
    }
}
