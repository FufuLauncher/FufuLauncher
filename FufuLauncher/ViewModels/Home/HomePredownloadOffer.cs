/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.ViewModels;

internal sealed class HomePredownloadOffer(Version target, Func<Task<bool>> isCacheComplete)
{
    private int _cacheCheck;
    public Version Target { get; } = target;
    public bool NeedsDownload { get; private set; }

    public async Task RefreshCacheAsync()
    {
        // The local chunk scan can be slow. Only publish the latest result.
        int check = ++_cacheCheck;
        bool complete = await Task.Run(isCacheComplete);
        if (check == _cacheCheck) NeedsDownload = !complete;
    }

    public void MarkComplete()
    {
        _cacheCheck++;
        NeedsDownload = false;
    }
}
