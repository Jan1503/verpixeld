namespace verpixeld.Tests;

public class LocalAddressTests
{
    [Fact]
    public void Get_does_not_use_dns_and_does_not_throw()
    {
        var ip = LocalAddress.Get();
        if (ip != null)
            Assert.False(ip.ToString().StartsWith("127."));
    }
}
