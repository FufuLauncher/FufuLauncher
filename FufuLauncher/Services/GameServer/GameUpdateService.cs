/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Helpers;
using FufuLauncher.Models.GameServer;
using FufuLauncher.Protobuf;

namespace FufuLauncher.Services.GameServer;

public sealed partial class GameUpdateService
{
    private const long TempFileMarginBytes = 1024L * 1024L * 1024L;

    private readonly SophonBuildClient _sophonBuildClient;
    private readonly ChunkDownloader _chunkDownloader;
    private readonly GameServerConfigurationService _configurationService;
    private readonly GameChannelSdkService _gameChannelSdkService;

    public GameUpdateService(SophonBuildClient sophonBuildClient, ChunkDownloader chunkDownloader,
        GameServerConfigurationService configurationService, GameChannelSdkService gameChannelSdkService)
    {
        _sophonBuildClient = sophonBuildClient;
        _chunkDownloader = chunkDownloader;
        _configurationService = configurationService;
        _gameChannelSdkService = gameChannelSdkService;
    }

    #region 公开入口

    public async Task<GameUpdateResult> PredownloadAsync(string gameDir, GameServerScheme currentScheme,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null, Func<GameUpdatePlan, Task<bool>>? confirmAsync = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);

        using var lease = await GameServerOperation.EnterAsync(gameDir, token, requireClosed: false,
                access: GameDirectoryAccess.ChunkCache)
            .ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameUpdateContext(gameDir, currentScheme, progress, log, token, downloadMonitor);
        string? localVersion = _configurationService.TryGetGameVersion(gameDir);
        if (string.IsNullOrEmpty(localVersion))
        {
            log("GameUpdate_UnknownLocalVersion".GetLocalized());
            return GameUpdateResult.Failed;
        }

        log("GameServer_StageFetchBranches".GetLocalized());
        SophonBranchPayload preBranch = await _sophonBuildClient.GetBranchPayloadAsync(currentScheme, true, token)
            .ConfigureAwait(false);
        if (string.Equals(preBranch.Tag, localVersion, StringComparison.Ordinal))
        {
            log("GameUpdate_NoPredownloadNeeded".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        log("GameServer_StageDecodeManifests".GetLocalized());
        var fields = InstalledFields(gameDir, currentScheme);
        var downloads = await ResolveDownloadsAsync(context, localVersion, preBranch, fields,
            predownload: true, install: false).ConfigureAwait(false);
        if (downloads.Patches.Count > 0) context = context.ForPatches();
        var blocks = downloads.Blocks;
        if (blocks.Count == 0)
        {
            log("GameUpdate_NoPredownloadNeeded".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        ChunkCacheScan scan = await ScanChunkCacheAsync(context, blocks).ConfigureAwait(false);
        bool needsDownload = scan.PendingBytes > 0;

        if (needsDownload)
        {
            EnsureFreeSpace(context, scan.PendingBytes);
        }

        var plan = new GameUpdatePlan(GameUpdateOperationKind.Predownload, preBranch.Tag, scan.PendingBytes,
            scan.TotalBytes, downloads.Patches.Count > 0);
        if (needsDownload && confirmAsync is not null && !await confirmAsync(plan).ConfigureAwait(false))
        {
            log("AdvancedServerSwitch_Cancelled".GetLocalized());
            return GameUpdateResult.Cancelled;
        }

        log(string.Format("GameUpdate_PlanSummary".GetLocalized(), ToSizeString(scan.PendingBytes), preBranch.Tag));

        if (needsDownload)
        {
            if (downloads.Patches.Count > 0)
            {
                await PredownloadPatchesAsync(context, downloads.Patches, scan).ConfigureAwait(false);
            }
            else
            {
                await DownloadOperationChunksAsync(context, downloads.Operations,
                    "GameServer_StageDownloadChunks".GetLocalized(), scan).ConfigureAwait(false);
            }
        }

        token.ThrowIfCancellationRequested();
        if (!GameChunkCache.HasAllBlocks(context.ChunksDir, blocks, token))
            throw new IOException("GameUpdate_IncompletePatchData".GetLocalized());
        if (SophonBuildClient.ParseGameVersion(preBranch.Tag) is { } target)
            _expectedBlocks = new ExpectedBlocks(gameDir, currentScheme, localVersion, target, fields,
                context.ChunksDir, blocks, DateTimeOffset.UtcNow.AddMinutes(10));
        log("GameUpdate_PredownloadDone".GetLocalized());

        return GameUpdateResult.Completed;
    }

    public async Task<GameUpdateResult> UpdateAsync(string gameDir, GameServerScheme currentScheme,
        bool usePredownloadAsTarget,
        IProgress<GameServerConversionProgress> progress, Action<string> log, CancellationToken token = default,
        GameServerDownloadMonitor? downloadMonitor = null, Func<GameUpdatePlan, Task<bool>>? confirmAsync = null)
    {
        ArgumentNullException.ThrowIfNull(currentScheme);

        using var lease = await GameServerOperation.EnterAsync(gameDir, token, requireClosed: false)
            .ConfigureAwait(false);
        EnsureDirectoryPermissions(gameDir);

        var context = new GameUpdateContext(gameDir, currentScheme, progress, log, token, downloadMonitor);
        string? localVersion = _configurationService.TryGetGameVersion(gameDir);
        if (string.IsNullOrEmpty(localVersion))
        {
            log("GameUpdate_UnknownLocalVersion".GetLocalized());
            return GameUpdateResult.Failed;
        }

        log("GameServer_StageFetchBranches".GetLocalized());
        SophonBranchPayload targetBranch = await _sophonBuildClient
            .GetBranchPayloadAsync(currentScheme, usePredownloadAsTarget, token).ConfigureAwait(false);
        if (string.Equals(targetBranch.Tag, localVersion, StringComparison.Ordinal))
        {
            log("GameUpdate_AlreadyLatest".GetLocalized());
            return GameUpdateResult.NothingToDo;
        }

        log("GameServer_StageDecodeManifests".GetLocalized());
        var downloads = await ResolveDownloadsAsync(context, localVersion, targetBranch,
            InstalledFields(gameDir, currentScheme), usePredownloadAsTarget, install: true).ConfigureAwait(false);
        var patchAssets = downloads.Patches;
        var operations = downloads.Operations;
        // Full-manifest repairs always use ordinary chunks, even after a differential update.
        var downloadContext = patchAssets.Count > 0 ? context.ForPatches() : context;
        var scan = await ScanChunkCacheAsync(downloadContext, downloads.Blocks).ConfigureAwait(false);
        long downloadTotalBytes = scan.PendingBytes;
        long installTotalBytes = patchAssets.Count > 0
            ? patchAssets.Sum(asset => asset.FileData.FileSize)
            : operations.Where(operation => operation.Kind != GameUpdateAssetOperationKind.Delete)
                .Sum(operation => operation.NewAsset!.AssetSize);
        EnsureFreeSpace(context, downloadTotalBytes, installTotalBytes);

        var plan = new GameUpdatePlan(
            usePredownloadAsTarget ? GameUpdateOperationKind.ApplyPredownload : GameUpdateOperationKind.Update,
            targetBranch.Tag, downloadTotalBytes, installTotalBytes, patchAssets.Count > 0);
        if (confirmAsync is not null && !await confirmAsync(plan).ConfigureAwait(false))
        {
            log("AdvancedServerSwitch_Cancelled".GetLocalized());
            return GameUpdateResult.Cancelled;
        }

        log(string.Format("GameUpdate_PlanSummary".GetLocalized(), ToSizeString(downloadTotalBytes), targetBranch.Tag));

        if (patchAssets.Count > 0)
        {
            log("GameUpdate_StageApplyPatches".GetLocalized());
            await InstallOrPatchAssetsAsync(downloadContext, patchAssets).ConfigureAwait(false);
            DeletePatchDeprecatedFiles(context, downloads.PatchBuild!);
        }
        else
        {
            await UpdateDiffAssetsAsync(context, operations, scan).ConfigureAwait(false);
        }

        await _gameChannelSdkService.EnsureSdkAndDeprecatedFilesAsync(gameDir, currentScheme, log, token,
            downloadMonitor is null ? null : downloadMonitor.AddBytes).ConfigureAwait(false);

        log("GameServer_StageVerify".GetLocalized());
        foreach (var (source, manifest) in downloads.Targets)
        {
            List<AssetProperty> brokenAssets = await VerifyAssetsAsync(context, manifest).ConfigureAwait(false);
            if (brokenAssets.Count == 0) continue;

            log(string.Format("GameServer_RepairFound".GetLocalized(), brokenAssets.Count));
            var repairOperations = brokenAssets
                .Select(asset => GameUpdateAssetOperation.Add(source.ChunkPrefix, source.ChunkSuffix, asset))
                .ToList();
            await UpdateDiffAssetsAsync(context, repairOperations).ConfigureAwait(false);
            brokenAssets = await VerifyAssetsAsync(context, manifest).ConfigureAwait(false);
            if (brokenAssets.Count > 0)
            {
                log(string.Format("GameUpdate_RepairFailed".GetLocalized(), brokenAssets.Count));
                return GameUpdateResult.Failed;
            }
            log("GameServer_RepairDone".GetLocalized());
        }
        log("GameServer_VerifyOk".GetLocalized());

        token.ThrowIfCancellationRequested();
        WriteGameVersion(gameDir, targetBranch.Tag);

        log("GameServer_StageCleanup".GetLocalized());
        _expectedBlocks = null;
        try
        {
            if (patchAssets.Count > 0)
                GameChunkCache.DeleteUsed(downloadContext.ChunksDir, downloadContext.ValidatedChunks.Keys);
            if (!context.ValidatedChunks.IsEmpty)
                GameChunkCache.DeleteUsed(context.ChunksDir, context.ValidatedChunks.Keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log(string.Format("GameServer_ChunkCleanupFailed".GetLocalized(), ex.Message));
        }

        return GameUpdateResult.Completed;
    }

    #endregion
}
