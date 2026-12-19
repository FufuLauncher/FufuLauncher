using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FufuLauncher.Constants;
using FufuLauncher.Constants.MiHoYo;
using FufuLauncher.Models.MiHoYo.Passport;
using FufuLauncher.Services.MiHoYo.Networking;
using FufuLauncher.Services.MiHoYo.Passport;
using FufuLauncher.Services.MiHoYo.Transport;
using Xunit;

namespace FufuLauncher.Tests;

public sealed class OverseaCookieAndDsTests
{
    [Fact]
    public void CookieModePreservesV2MidCookies()
    {
        var cookies = new Dictionary<string, string>
        {
            ["cookie_token_v2"] = "v2_ct",
            ["account_id_v2"] = "123456",
            ["account_mid_v2"] = "mid_abc",
            ["ltoken_v2"] = "v2_lt",
            ["ltuid_v2"] = "123456",
            ["ltmid_v2"] = "mid_abc",
        };

        string header = BbsRequestBuilder.BuildCookieString(cookies, BbsRequestBuilder.CookieMode.Cookie);

        Assert.Contains("account_id_v2=123456", header);
        Assert.Contains("cookie_token_v2=v2_ct", header);
        Assert.Contains("account_mid_v2=mid_abc", header);
        Assert.Contains("ltoken_v2=v2_lt", header);
        Assert.Contains("ltuid_v2=123456", header);
        Assert.Contains("ltmid_v2=mid_abc", header);
    }

    [Fact]
    public void CookieModeFallsBackToGenericMidForV2Tokens()
    {
        var cookies = new Dictionary<string, string>
        {
            ["ltoken_v2"] = "v2_lt",
            ["ltuid_v2"] = "123456",
            ["mid"] = "mid_fallback",
        };

        string header = BbsRequestBuilder.BuildCookieString(cookies, BbsRequestBuilder.CookieMode.Cookie);

        Assert.Contains("ltoken_v2=v2_lt", header);
        Assert.Contains("ltuid_v2=123456", header);
        Assert.Contains("ltmid_v2=mid_fallback", header);
    }

    [Fact]
    public void CalculateDs1DoesNotLeakSaltAndCalculateOsDs1MatchesExpectedFormat()
    {
        string ds1 = MiHoYoHeaderFactory.CalculateDs1(HeaderSalts.CnX4, "a=1", "{}");
        var parts = ds1.Split(',');
        Assert.Equal(3, parts.Length);
        Assert.DoesNotContain(HeaderSalts.CnX4, ds1);

        string osDs = MiHoYoHeaderFactory.CalculateOsDs1();
        var osParts = osDs.Split(',');
        Assert.Equal(3, osParts.Length);
        Assert.Equal(6, osParts[1].Length);
        string expected = Convert.ToHexString(
                MD5.HashData(Encoding.UTF8.GetBytes($"salt={HeaderSalts.OsWebDs1}&t={osParts[0]}&r={osParts[1]}")))
            .ToLowerInvariant();
        Assert.Equal(expected, osParts[2]);
    }

    [Fact]
    public void AppleOAuthUrlUsesResponseType()
    {
        string url = OverseaThirdPartyOAuth.BuildLoginUrl(OverseaThirdPartyKind.Apple, "en-us");
        Assert.Contains("&response_type=code id_token", url);
        Assert.DoesNotContain("&response_id=", url);
    }

    [Fact]
    public void RiskOmitsNullVerifyStringWhenSerialized()
    {
        var risk = new Risk { RiskTicket = "ticket-123", VerifyString = null };
        string json = JsonSerializer.Serialize(risk);
        Assert.Contains("\"risk_ticket\":\"ticket-123\"", json);
        Assert.DoesNotContain("verify_str", json);
    }

    [Fact]
    public void OverseaEndpointsPointToHoyolabGameRecordAndCleanResignPath()
    {
        Assert.Equal("https://sg-public-api.hoyolab.com/event/game_record/genshin/api",
            ApiEndpoints.OverseaEventGameRecordApiBase);
        Assert.Equal("https://bbs-api-os.hoyolab.com/game_record/genshin/api",
            ApiEndpoints.OverseaGameRecordApiBase);
        Assert.Equal("/event/sol/resign", ApiEndpoints.OverseaSignResignPath);
    }
}
