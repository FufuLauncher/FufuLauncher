/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Helpers;

namespace FufuLauncher.Services.GameServer;

internal static class GameServerOperation
{
    private static readonly GameDirectoryLock DirectoryLock = new();

    public static async Task<IDisposable> EnterAsync(string gameDir, CancellationToken token, bool requireClosed = true,
        GameDirectoryAccess access = GameDirectoryAccess.All)
    {
        token.ThrowIfCancellationRequested();
        var lease = DirectoryLock.TryAcquire(gameDir, access)
            ?? throw new InvalidOperationException("GameServer_OperationInProgress".GetLocalized());
        try
        {
            if (requireClosed)
                await EnsureGameClosedAsync().ConfigureAwait(false);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public static async Task EnsureGameClosedAsync()
    {
        if (await GameProcessHelper.IsGameRunningAsync().ConfigureAwait(false))
        {
            throw new InvalidOperationException("GameServer_CloseGameFirst".GetLocalized());
        }
    }
}