using SpotCheck.Phone.Core.Brain;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

public sealed class BrainAddressTests
{
    [Theory]
    [InlineData("192.168.1.20:5000", "http://192.168.1.20:5000", "ws://192.168.1.20:5000/ws")]
    [InlineData("  http://brain.local:5000/ ", "http://brain.local:5000", "ws://brain.local:5000/ws")]
    [InlineData("wss://brain.example.com/ws", "https://brain.example.com", "wss://brain.example.com/ws")]
    [InlineData("ws://10.0.0.4:5000/ws/", "http://10.0.0.4:5000", "ws://10.0.0.4:5000/ws")]
    [InlineData("https://example.com/brain/", "https://example.com/brain", "wss://example.com/brain/ws")]
    public void Typed_addresses_are_understood(string typed, string baseUrl, string webSocketUrl)
    {
        BrainAddress address = BrainAddress.TryParse(typed)!;
        Assert.Equal(baseUrl, address.BaseUrl);
        Assert.Equal(webSocketUrl, address.WebSocketUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("ftp://brain")]
    [InlineData("two words")]
    [InlineData("http://")]
    public void Anything_else_is_not_an_address(string? typed) => Assert.Null(BrainAddress.TryParse(typed));

    [Theory]
    [InlineData("192.168.1.20:5000")]
    [InlineData("http://10.0.0.4:5000")]
    [InlineData("http://172.16.0.2")]
    [InlineData("http://100.100.1.2:5000")]
    [InlineData("http://[fd00::1]:5000")]
    [InlineData("http://brain.local:5000")]
    [InlineData("http://brain:5000")]
    public void Home_private_and_local_names_need_the_permission(string url) => Assert.True(BrainAddress.TryParse(url)!.IsLocalNetwork);

    [Theory]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("http://localhost:5000")]
    [InlineData("https://brain.example.com")]
    [InlineData("http://172.32.0.1")]
    [InlineData("http://100.128.0.1")]
    public void The_usb_address_and_public_servers_do_not(string url) => Assert.False(BrainAddress.TryParse(url)!.IsLocalNetwork);

    [Theory]
    [InlineData("http://brain:5000/gyms", true)]
    [InlineData("http://brain:5001/gyms", false)]
    [InlineData("https://brain:5000/gyms", false)]
    [InlineData("http://brain:5000@evil.example/gyms", false)]
    [InlineData("http://brain.evil.example:5000/", false)]
    [InlineData("javascript:alert(1)", false)]
    public void Only_the_brains_own_pages_are_trusted(string url, bool isTrusted) =>
        Assert.Equal(isTrusted, BrainAddress.TryParse("brain:5000")!.Serves(url));
}
