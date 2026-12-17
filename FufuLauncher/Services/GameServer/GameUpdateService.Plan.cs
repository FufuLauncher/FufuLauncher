/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Constants;
using FufuLauncher.Helpers;
using FufuLauncher.Models.GameServer;
using FufuLauncher.Protobuf;

namespace FufuLauncher.Services.GameServer;

public sealed partial class GameUpdateService
{
    private sealed record TargetManifest(SophonBranchInfo Source, SophonManifestProto Data);

    private sealed record Downloads(SophonDecodedPatchBuild? PatchBuild, List<SophonPatchAsset> Patches,
        List<GameUpdateAssetOperation> Operations, List<TargetManifest> Targets)
    {
        public Dictionary<string, long> Blocks { get; } = GetDownloadBlocks(Patches, Operations);
    }

    private static HashSet<string> InstalledFields(string gameDir, GameServerScheme scheme)
    {
        string data = Path.Combine(gameDir, scheme.IsOversea ? GameConstants.OS_DATA_DIR : GameConstants.CN_DATA_DIR);
        var voices = GetInstalledVoiceFolders(Path.Combine(data, "StreamingAssets", "AudioAssets"),
            Path.Combine(data, "Persistent", "AudioAssets"));
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game" };
        fields.UnionWith(voices.Keys);
        foreach (var (folder, _, field) in VoiceLanguages)
        {
            if (File.Exists(Path.Combine(gameDir, $"Audio_{folder}_pkg_version")))
                fields.Add(field);
        }

        return fields;
    }

    // All entry points must select the same depots, including when the patch API is unavailable.
    private async Task<Downloads> ResolveDownloadsAsync(GameUpdateContext context, string localVersion,
        SophonBranchPayload branch, HashSet<string> fields, bool predownload, bool install, bool checkOnly = false)
    {
        var token = context.Token;
        var patch = await TryDecodePatchBuildAsync(context.Scheme, branch, localVersion, fields, token)
            .ConfigureAwait(false);
        List<SophonPatchAsset> patches = patch is null ? [] : EnumeratePatchAssets(patch);
        if (patches.Count > 0 && !install)
            return new Downloads(patch, patches, [], []);

        string[] languages = fields.Where(field => field != "game").ToArray();
        var sources = await _sophonBuildClient
            .GetUpdateSourcesAsync(context.Scheme, predownload, branch.Tag, languages, token).ConfigureAwait(false);
        sources.Languages.Add("game", sources.Game);

        var targets = new List<TargetManifest>();
        var operations = new List<GameUpdateAssetOperation>();
        Dictionary<string, SophonBranchInfo>? previous = null;
        if (patches.Count == 0)
        {
            try
            {
                var old = await _sophonBuildClient
                    .GetBranchManifestSourcesByTagAsync(context.Scheme, localVersion, languages, token)
                    .ConfigureAwait(false);
                previous = old.Languages;
                previous.Add("game", old.Game);
            }
            catch (Exception ex) when (!checkOnly && ex is not OperationCanceledException)
            {
                context.Log(string.Format("GameUpdate_LocalManifestUnavailable".GetLocalized(), ex.Message));
            }
        }

        foreach (var (field, source) in sources.Languages)
        {
            SophonManifestProto target = await _sophonBuildClient.DownloadManifestAsync(source, token)
                .ConfigureAwait(false);
            if (install) targets.Add(new TargetManifest(source, target));
            if (patches.Count > 0) continue;

            if (previous != null && previous.TryGetValue(field, out var oldSource))
            {
                try
                {
                    var local = await _sophonBuildClient.DownloadManifestAsync(oldSource, token).ConfigureAwait(false);
                    operations.AddRange(BuildDiffOperations(local, target, source.ChunkPrefix, source.ChunkSuffix));
                    continue;
                }
                catch (Exception ex) when (!checkOnly && ex is not OperationCanceledException)
                {
                    context.Log(string.Format("GameUpdate_LocalManifestUnavailable".GetLocalized(), ex.Message));
                }
            }

            // A badge check must never trigger a full game verification.
            if (checkOnly) throw new InvalidDataException("GameServer_NoManifests".GetLocalized());
            var broken = await VerifyAssetsAsync(context, target).ConfigureAwait(false);
            operations.AddRange(broken.Select(asset =>
                GameUpdateAssetOperation.Add(source.ChunkPrefix, source.ChunkSuffix, asset)));
        }

        return new Downloads(patch, patches, operations, targets);
    }

    // Cache only expected block metadata. Completion always reflects the files currently on disk.
    private sealed record ExpectedBlocks(string Directory, GameServerScheme Scheme, string Local, Version Target,
        HashSet<string> Fields, string CacheDirectory, Dictionary<string, long> Blocks, DateTimeOffset Expires);

    private volatile ExpectedBlocks? _expectedBlocks;

    internal async Task<bool> IsPredownloadFinishedAsync(string gameDir, GameServerScheme scheme, Version target,
        CancellationToken token = default)
    {
        try
        {
            if (!GameChunkCache.HasFiles(Path.Combine(gameDir, GameChunkCache.Patches)) &&
                !GameChunkCache.HasFiles(Path.Combine(gameDir, GameChunkCache.Chunks))) return false;
            string? local = _configurationService.TryGetGameVersion(gameDir);
            if (string.IsNullOrEmpty(local) || SophonBuildClient.ParseGameVersion(local) >= target) return false;

            var fields = InstalledFields(gameDir, scheme);
            var expected = _expectedBlocks;
            if (expected is null || expected.Directory != gameDir || !expected.Scheme.Equals(scheme) ||
                expected.Local != local || expected.Target != target || !expected.Fields.SetEquals(fields) ||
                expected.Expires <= DateTimeOffset.UtcNow)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var branch = await _sophonBuildClient.GetBranchPayloadAsync(scheme, true, timeout.Token)
                    .ConfigureAwait(false);
                if (SophonBuildClient.ParseGameVersion(branch.Tag) != target) return false;
                var read = new GameUpdateContext(gameDir, scheme, new Progress<GameServerConversionProgress>(),
                    _ => { }, timeout.Token);
                var downloads = await ResolveDownloadsAsync(read, local, branch, fields, true, false, checkOnly: true)
                    .ConfigureAwait(false);
                string cache = downloads.Patches.Count > 0 ? GameChunkCache.Patches : GameChunkCache.Chunks;
                expected = new ExpectedBlocks(gameDir, scheme, local, target, fields, Path.Combine(gameDir, cache),
                    downloads.Blocks, DateTimeOffset.UtcNow.AddMinutes(10));
                _expectedBlocks = expected;
            }
            return GameChunkCache.HasAllBlocks(expected.CacheDirectory, expected.Blocks, token);
        }
        catch (Exception ex)
        {
            DebugLog.Info(nameof(GameUpdateService), $"Cannot check predownload ({ex.GetType().Name}).");
            return false;
        }
    }
}
