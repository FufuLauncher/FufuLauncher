using FufuLauncher.Models.MiHoYo.Identity;

namespace FufuLauncher.Services.MiHoYo;

// Tests supply PassportClient's device callback without loading Windows device services.
public sealed class AccountIdentityService
{
    internal Task<DeviceIdentity> GetDeviceAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Inject the device callback in tests.");
}
