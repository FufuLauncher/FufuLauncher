/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Services.GameServer;

[Flags]
internal enum GameDirectoryAccess
{
    GameFiles = 1,
    ChunkCache = 2,
    All = GameFiles | ChunkCache
}

internal sealed class GameDirectoryLock
{
    private readonly Dictionary<string, GameDirectoryAccess> _active = new(StringComparer.OrdinalIgnoreCase);

    public IDisposable? TryAcquire(string gameDir, GameDirectoryAccess access)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
        lock (_active)
        {
            var held = _active.GetValueOrDefault(path);
            if ((held & access) != 0) return null;

            _active[path] = held | access;
            return new Lease(this, path, access);
        }
    }

    private sealed class Lease(GameDirectoryLock owner, string path, GameDirectoryAccess access) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (owner._active)
            {
                if (_disposed) return;
                _disposed = true;

                var remaining = owner._active[path] & ~access;
                if (remaining == 0) owner._active.Remove(path);
                else owner._active[path] = remaining;
            }
        }
    }
}
