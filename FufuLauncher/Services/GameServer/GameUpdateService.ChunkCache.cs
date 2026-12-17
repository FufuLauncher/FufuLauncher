/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.Concurrent;
using FufuLauncher.Helpers;
using FufuLauncher.Models.GameServer;

namespace FufuLauncher.Services.GameServer;

public sealed partial class GameUpdateService
{
    private sealed record ChunkCacheScan(
        IReadOnlyList<string> CachedNames,
        IReadOnlyList<string> PendingNames,
        long CachedBytes,
        long TotalBytes)
    {
        public long PendingBytes => TotalBytes - CachedBytes;
    }

    private async Task<ChunkCacheScan> ScanChunkCacheAsync(GameUpdateContext context,
        IReadOnlyDictionary<string, long> blocks)
    {
        GameChunkCache.ValidateDirectory(context.ChunksDir);
        if (blocks.Count == 0)
        {
            return new ChunkCacheScan([], [], 0, 0);
        }

        context.Progress.Report(GameServerConversionProgress.Status("GameUpdate_ScanChunks".GetLocalized()));

        var cachedNames = new ConcurrentBag<string>();
        var pendingNames = new ConcurrentBag<string>();
        long cachedBytes = 0;

        await Parallel.ForEachAsync(blocks, context.ParallelOptions, async (block, token) =>
        {
            bool cached = await _chunkDownloader
                .IsCachedBlobValidAsync(context.ChunksDir, block.Key, block.Value, token).ConfigureAwait(false);
            if (cached)
            {
                context.ValidatedChunks.TryAdd(block.Key, 0);
                Interlocked.Add(ref cachedBytes, block.Value);
                cachedNames.Add(block.Key);
                return;
            }

            pendingNames.Add(block.Key);
        }).ConfigureAwait(false);

        ChunkCacheScan scan = new(cachedNames.ToList(), pendingNames.ToList(), cachedBytes, blocks.Values.Sum());
        LogReusedChunks(context, scan);
        return scan;
    }

    private static void LogReusedChunks(GameUpdateContext context, ChunkCacheScan scan)
    {
        if (scan.CachedNames.Count == 0)
        {
            return;
        }

        context.Log(string.Format("GameUpdate_ReuseCachedChunks".GetLocalized(), scan.CachedNames.Count,
            ToSizeString(scan.CachedBytes), scan.PendingNames.Count, ToSizeString(scan.PendingBytes)));
    }
}
