using AcceptanceTestsWebAPI.Services;
using Microsoft.Extensions.Options;

namespace Tests.AcceptanceTestsWebAPI;

public sealed class AzureBlobContainerProviderTests
{
    [Fact]
    public void GetContainerUsesConfiguredAccountNameAndKey()
    {
        var options = Options.Create(new DatabaseFetchOptions
        {
            StorageAccountName = "testaccount",
            StorageAccountKey = "dGVzdC1rZXk="
        });
        var provider = new AzureBlobContainerProvider(options);

        var container = provider.GetContainer("test-container");

        Assert.Equal(new Uri("https://testaccount.blob.core.windows.net/test-container"), container.Uri);
    }

    [Theory]
    [InlineData("", "dGVzdC1rZXk=", "DatabaseFetch:StorageAccountName")]
    [InlineData("testaccount", "", "DatabaseFetch:StorageAccountKey")]
    public void GetContainerRequiresAccountNameAndKey(string accountName, string accountKey, string setting)
    {
        var options = Options.Create(new DatabaseFetchOptions
        {
            StorageAccountName = accountName,
            StorageAccountKey = accountKey
        });
        var provider = new AzureBlobContainerProvider(options);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => provider.GetContainer("test-container"));

        Assert.Contains(setting, exception.Message, StringComparison.Ordinal);
    }
}
